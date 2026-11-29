using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayBridge.SDK.Enums;
using PayBridge.SDK.Test.Helpers;
using Xunit;

namespace PayBridge.SDK.Test.Unit;

[Trait("Category", "Unit")]
public class PaystackGatewayTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Constructor_RequiresSecretKey(string? key)
    {
        var options = Options.Create(GatewayConfigFactory.BuildPaystack(key!));
        Assert.Throws<InvalidOperationException>(() =>
            new PaystackGateway(options, NullLogger<PaystackGateway>.Instance));
    }

    [Fact]
    public async Task CreatePaymentAsync_SendsPaystackPayloadAndReturnsHostedCheckout()
    {
        var handler = new MockHttpMessageHandler().RespondWith(HttpStatusCode.OK, """
            {"status":true,"data":{"authorization_url":"https://checkout.paystack.com/example","access_code":"access"}}
            """);

        var result = await Gateway(handler).CreatePaymentAsync(PaymentRequestFactory.Build(request =>
        {
            request.Amount = 2500.50m;
            request.RedirectUrl = string.Empty;
        }));

        Assert.True(result.Success);
        Assert.Equal(PaymentStatus.Pending, result.Status);
        Assert.Equal("https://checkout.paystack.com/example", result.CheckoutUrl);
        Assert.Equal("access", result.GatewayResponse["access_code"]);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.paystack.co/transaction/initialize", request.RequestUri?.AbsoluteUri);
        Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
        Assert.Equal("sk_test_paystack_secret", request.Headers.Authorization?.Parameter);
        using var json = JsonDocument.Parse(Assert.Single(handler.RequestBodies)!);
        var body = json.RootElement;
        Assert.Equal(250050, body.GetProperty("amount").GetInt32());
        Assert.Equal("NGN", body.GetProperty("currency").GetString());
        Assert.Equal("test@paybridge.dev", body.GetProperty("email").GetString());
        Assert.Equal(result.TransactionReference, body.GetProperty("reference").GetString());
        Assert.Matches("^PS-[a-f0-9]{32}$", result.TransactionReference);
        Assert.False(body.TryGetProperty("callback_url", out _));
        using var metadata = JsonDocument.Parse(body.GetProperty("metadata").GetString()!);
        Assert.Equal("ORD-001", metadata.RootElement.GetProperty("additional_info").GetProperty("order_id").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task CreatePaymentAsync_PreservesExplicitCallback(HttpStatusCode statusCode)
    {
        var handler = new MockHttpMessageHandler().RespondWith(statusCode,
            """{"status":false,"message":"Checkout unavailable"}""");

        var result = await Gateway(handler).CreatePaymentAsync(PaymentRequestFactory.Build());

        Assert.False(result.Success);
        Assert.Equal(PaymentStatus.Failed, result.Status);
        Assert.Equal("Checkout unavailable", result.Message);
        using var json = JsonDocument.Parse(Assert.Single(handler.RequestBodies)!);
        Assert.Equal("https://paybridge.dev/callback", json.RootElement.GetProperty("callback_url").GetString());
    }

    [Fact]
    public async Task CreatePaymentAsync_PreservesTransportFailureForCaller()
    {
        var options = Options.Create(GatewayConfigFactory.BuildPaystack());
        var gateway = new PaystackGateway(options, NullLogger<PaystackGateway>.Instance, new FailingHttpClientFactory());

        var exception = await Assert.ThrowsAsync<Exception>(() =>
            gateway.CreatePaymentAsync(PaymentRequestFactory.Build()));

        Assert.IsType<HttpRequestException>(exception.InnerException);
    }

    [Theory]
    [InlineData("success", PaymentStatus.Successful)]
    [InlineData("failed", PaymentStatus.Failed)]
    [InlineData("abandoned", PaymentStatus.Cancelled)]
    [InlineData("pending", PaymentStatus.Pending)]
    public async Task VerifyPaymentAsync_MapsStatusAndOptionalFields(string providerStatus, PaymentStatus expected)
    {
        var handler = new MockHttpMessageHandler().RespondWith(HttpStatusCode.OK, $$$"""
            {"status":true,"data":{"status":"{{{providerStatus}}}","amount":250050,"currency":"NGN",
            "channel":"card","gateway_response":"Approved","paid_at":null,"fees":null,"metadata":""}}
            """);

        var result = await Gateway(handler).VerifyPaymentAsync("sample-001");

        Assert.True(result.Success);
        Assert.Equal(expected, result.Status);
        Assert.Equal(2500.50m, result.Amount);
        Assert.Equal("NGN", result.Currency);
        Assert.Equal(0m, result.Fee);
        Assert.Empty(result.Metadata);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/transaction/verify/sample-001", request.RequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task VerifyPaymentAsync_ReadsPaidTimestampFeesAndMetadata()
    {
        var handler = new MockHttpMessageHandler().RespondWith(HttpStatusCode.OK, """
            {"status":true,"data":{"status":"success","amount":250050,"currency":"NGN",
            "channel":"card","gateway_response":"Approved","paid_at":"2026-01-01T12:34:00Z","fees":3000,
            "metadata":{"additional_info":{"order_id":"ORD-001"}}}}
            """);

        var result = await Gateway(handler).VerifyPaymentAsync("sample-001");

        Assert.Equal(new DateTime(2026, 1, 1, 12, 34, 0, DateTimeKind.Utc), result.PaymentDate);
        Assert.Equal(DateTimeKind.Utc, result.PaymentDate.Kind);
        Assert.Equal(30m, result.Fee);
        Assert.Equal("ORD-001", result.Metadata["order_id"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task VerifyPaymentAsync_ReturnsProviderRejection(HttpStatusCode statusCode)
    {
        var handler = new MockHttpMessageHandler().RespondWith(statusCode,
            """{"status":false,"message":"Transaction reference not found"}""");

        var result = await Gateway(handler).VerifyPaymentAsync("missing");

        Assert.False(result.Success);
        Assert.Equal(PaymentStatus.Failed, result.Status);
        Assert.Equal("Transaction reference not found", result.Message);
    }

    [Theory]
    [InlineData("pending", PaymentStatus.Pending, true)]
    [InlineData("processing", PaymentStatus.Pending, true)]
    [InlineData("needs-attention", PaymentStatus.Pending, true)]
    [InlineData("processed", PaymentStatus.Refunded, true)]
    [InlineData("failed", PaymentStatus.Failed, false)]
    public async Task RefundPaymentAsync_MapsNumericIdAndProviderStatus(string providerStatus, PaymentStatus expected, bool success)
    {
        var handler = new MockHttpMessageHandler().RespondWith(HttpStatusCode.OK, $$$"""
            {"status":true,"message":"Refund response","data":{"id":3018284,"amount":1050,
            "status":"{{{providerStatus}}}","created_at":"2021-12-16T09:21:17.016Z"}}
            """);

        var result = await Gateway(handler).RefundPaymentAsync(PaymentRequestFactory.BuildRefund(request =>
        {
            request.TransactionReference = "sample-001";
            request.Amount = 10.50m;
        }));

        Assert.Equal(success, result.Success);
        Assert.Equal(expected, result.Status);
        Assert.Equal("3018284", result.RefundReference);
        Assert.Equal(10.50m, result.Amount);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/refund", request.RequestUri?.AbsolutePath);
        using var json = JsonDocument.Parse(Assert.Single(handler.RequestBodies)!);
        Assert.Equal("sample-001", json.RootElement.GetProperty("transaction").GetString());
        Assert.Equal(1050, json.RootElement.GetProperty("amount").GetInt32());
        Assert.Equal("Customer requested refund", json.RootElement.GetProperty("merchant_note").GetString());
    }

    [Fact]
    public async Task RefundPaymentAsync_AcceptsStringIdAndMissingOptionalFields()
    {
        var handler = new MockHttpMessageHandler().RespondWith(HttpStatusCode.OK, """
            {"status":true,"data":{"id":"refund-001","amount":1050}}
            """);

        var result = await Gateway(handler).RefundPaymentAsync(PaymentRequestFactory.BuildRefund());

        Assert.True(result.Success);
        Assert.Equal("refund-001", result.RefundReference);
        Assert.Equal(PaymentStatus.Pending, result.Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task RefundPaymentAsync_OmitsAmountForFullRefund(HttpStatusCode statusCode)
    {
        var handler = new MockHttpMessageHandler().RespondWith(statusCode,
            """{"status":false,"message":"Refund unavailable"}""");

        var result = await Gateway(handler).RefundPaymentAsync(
            PaymentRequestFactory.BuildRefund(request => request.Amount = 0));

        Assert.False(result.Success);
        Assert.Equal(PaymentStatus.Failed, result.Status);
        using var json = JsonDocument.Parse(Assert.Single(handler.RequestBodies)!);
        Assert.False(json.RootElement.TryGetProperty("amount", out _));
    }

    private static PaystackGateway Gateway(MockHttpMessageHandler handler) => new(
        Options.Create(GatewayConfigFactory.BuildPaystack()),
        NullLogger<PaystackGateway>.Instance,
        new MockHttpClientFactory(handler));

    private sealed class FailingHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new FailingHandler());

        private sealed class FailingHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromException<HttpResponseMessage>(new HttpRequestException("Connection lost"));
        }
    }
}
