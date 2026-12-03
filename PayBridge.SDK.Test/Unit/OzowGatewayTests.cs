using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using PayBridge.SDK.Application.Dtos;
using PayBridge.SDK.Enums;
using PayBridge.SDK.Helper;
using PayBridge.SDK.Test.Helpers;
using Xunit;

namespace PayBridge.SDK.Test.Unit;

[Trait("Category", "Unit")]
public sealed class OzowGatewayTests
{
    private const string TokenResponse = """{"access_token":"ozow-test-token","token_type":"Bearer","expires_in":3600}""";
    private const string PaymentCreatedResponse = """{"id":"pay_123","redirectUrl":"https://pay.ozow.com/checkout/pay_123","status":"Created"}""";
    private const string EmptyTransactionsResponse = """{"results":[],"meta":{"totalPages":1}}""";

    private static OzowGateway BuildGateway(MockHttpMessageHandler handler, bool isSandbox = true) =>
        new(
            new PaymentGatewayConfig
            {
                Ozow = new OzowConfig
                {
                    ClientId = "test_client_id",
                    ClientSecret = "test_client_secret",
                    SiteCode = "TST-TST-001",
                    IsSandbox = isSandbox
                }
            },
            new MockHttpClientFactory(handler),
            NullLogger<OzowGateway>.Instance);

    private static string TransactionsResponse(string merchantReference, string status, int totalPages = 1) =>
        JsonSerializer.Serialize(new
        {
            results = new[]
            {
                new
                {
                    id = "txn_123",
                    merchantReference,
                    status,
                    amount = new { currency = "ZAR", value = 250.50m },
                    createdDate = "2026-12-01T10:00:00Z",
                    completedDate = "2026-12-01T10:02:00Z"
                }
            },
            meta = new { totalPages }
        });

    private static async Task<(OzowGateway Gateway, MockHttpMessageHandler Handler, string Reference)> CreatePaymentAsync()
    {
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.OK, PaymentCreatedResponse);
        var gateway = BuildGateway(handler);
        var payment = await gateway.CreatePaymentAsync(
            PaymentRequestFactory.Build(request => request.Currency = "ZAR"));
        payment.Success.Should().BeTrue();
        return (gateway, handler, payment.TransactionReference);
    }

    [Fact]
    public void GatewayType_ReturnsOzow()
    {
        BuildGateway(new MockHttpMessageHandler()).GatewayType.Should().Be(PaymentGatewayType.Ozow);
    }

    [Fact]
    public async Task CreatePaymentAsync_RequestsPaymentsTokenThenPostsHostedCheckout()
    {
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.OK, PaymentCreatedResponse);

        var result = await BuildGateway(handler).CreatePaymentAsync(PaymentRequestFactory.Build(request =>
        {
            request.Amount = 250.50m;
            request.Currency = "zar";
            request.RedirectUrl = "https://shop.example/return";
            request.IdempotencyKey = "order-123";
        }));

        result.Success.Should().BeTrue();
        result.Status.Should().Be(PaymentStatus.Pending);
        result.CheckoutUrl.Should().Be("https://pay.ozow.com/checkout/pay_123");
        result.GatewayResponse!["paymentId"].Should().Be("pay_123");

        handler.Requests.Should().HaveCount(2);
        handler.Requests[0].Method.Should().Be(HttpMethod.Post);
        handler.Requests[0].RequestUri!.ToString().Should().Be("https://stagingone.ozow.com/v1/token");
        handler.RequestBodies[0].Should().Contain("grant_type=client_credentials").And.Contain("scope=payments");

        handler.Requests[1].RequestUri!.ToString().Should().Be("https://stagingone.ozow.com/v1/payments");
        handler.Requests[1].Headers.Authorization!.Scheme.Should().Be("Bearer");
        handler.Requests[1].Headers.Authorization!.Parameter.Should().Be("ozow-test-token");
        handler.Requests[1].Headers.GetValues("Idempotency-Key").Should().ContainSingle()
            .Which.Should().Be("order-123");

        using var payload = JsonDocument.Parse(handler.RequestBodies[1]!);
        var root = payload.RootElement;
        root.GetProperty("siteCode").GetString().Should().Be("TST-TST-001");
        root.GetProperty("amount").GetProperty("currency").GetString().Should().Be("ZAR");
        root.GetProperty("amount").GetProperty("value").GetDecimal().Should().Be(250.50m);
        root.GetProperty("merchantReference").GetString().Should().Be(result.TransactionReference);
        root.GetProperty("returnUrl").GetString().Should().Be("https://shop.example/return");
    }

    [Fact]
    public async Task CreatePaymentAsync_UsesLiveHost_WhenSandboxIsDisabled()
    {
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.OK, PaymentCreatedResponse);

        await BuildGateway(handler, isSandbox: false).CreatePaymentAsync(
            PaymentRequestFactory.Build(request => request.Currency = "ZAR"));

        handler.Requests.Should().OnlyContain(request => request.RequestUri!.Host == "one.ozow.com");
    }

    [Theory]
    [InlineData("NGN", 100, "https://shop.example/return")]
    [InlineData("ZAR", 0, "https://shop.example/return")]
    [InlineData("ZAR", 100, "")]
    public async Task CreatePaymentAsync_RejectsUnsupportedRequestWithoutHttpRequest(
        string currency,
        int amount,
        string redirectUrl)
    {
        var handler = new MockHttpMessageHandler();

        var result = await BuildGateway(handler).CreatePaymentAsync(PaymentRequestFactory.Build(request =>
        {
            request.Currency = currency;
            request.Amount = amount;
            request.RedirectUrl = redirectUrl;
        }));

        result.Success.Should().BeFalse();
        result.Status.Should().Be(PaymentStatus.Failed);
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task CreatePaymentAsync_ReturnsFailure_WhenOzowRejectsRequest()
    {
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.BadRequest, """{"message":"invalid"}""");

        var result = await BuildGateway(handler).CreatePaymentAsync(
            PaymentRequestFactory.Build(request => request.Currency = "ZAR"));

        result.Success.Should().BeFalse();
        result.Status.Should().Be(PaymentStatus.Failed);
    }

    [Fact]
    public async Task CreatePaymentAsync_ReturnsFailure_WhenCheckoutUrlIsMissing()
    {
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.OK, """{"id":"pay_123","status":"Created"}""");

        var result = await BuildGateway(handler).CreatePaymentAsync(
            PaymentRequestFactory.Build(request => request.Currency = "ZAR"));

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task CreatePaymentAsync_ThrowsGatewayException_WhenAuthenticationFails()
    {
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.Unauthorized, "{}");

        var act = () => BuildGateway(handler).CreatePaymentAsync(
            PaymentRequestFactory.Build(request => request.Currency = "ZAR"));

        (await act.Should().ThrowAsync<Exception>()).Which.GetType().Name.Should().Be("PaymentGatewayException");
    }

    [Theory]
    [InlineData("Successful", PaymentStatus.Successful)]
    [InlineData("Error", PaymentStatus.Failed)]
    [InlineData("Refunded", PaymentStatus.Refunded)]
    [InlineData("Incomplete", PaymentStatus.Cancelled)]
    [InlineData("Pending", PaymentStatus.Pending)]
    public async Task VerifyPaymentAsync_MapsTransactionStatus(string providerStatus, PaymentStatus expected)
    {
        var (gateway, handler, reference) = await CreatePaymentAsync();
        handler.RespondWith(HttpStatusCode.OK, TransactionsResponse(reference, providerStatus));

        var result = await gateway.VerifyPaymentAsync(reference);

        result.Status.Should().Be(expected);
        result.Success.Should().Be(expected == PaymentStatus.Successful);
        result.Amount.Should().Be(250.50m);
        result.Currency.Should().Be("ZAR");
        result.GatewayResponse!["transactionId"].Should().Be("txn_123");
    }

    [Fact]
    public async Task VerifyPaymentAsync_ReusesCachedPaymentsToken()
    {
        var (gateway, handler, reference) = await CreatePaymentAsync();
        handler.RespondWith(HttpStatusCode.OK, TransactionsResponse(reference, "Successful"));

        await gateway.VerifyPaymentAsync(reference);

        handler.Requests.Count(request => request.RequestUri!.AbsolutePath == "/v1/token").Should().Be(1);
        handler.LastRequest!.Method.Should().Be(HttpMethod.Get);
        handler.LastRequest.RequestUri!.Query.Should().Contain("siteCode=TST-TST-001");
    }

    [Fact]
    public async Task VerifyPaymentAsync_ReadsLaterPages_UntilReferenceIsFound()
    {
        var (gateway, handler, reference) = await CreatePaymentAsync();
        handler
            .RespondWith(HttpStatusCode.OK, TransactionsResponse("OTHER_REFERENCE", "Successful", totalPages: 2))
            .RespondWith(HttpStatusCode.OK, TransactionsResponse(reference, "Successful", totalPages: 2));

        var result = await gateway.VerifyPaymentAsync(reference);

        result.Status.Should().Be(PaymentStatus.Successful);
        handler.Requests[2].RequestUri!.Query.Should().Contain("offset=0");
        handler.Requests[3].RequestUri!.Query.Should().Contain("offset=50");
    }

    [Fact]
    public async Task VerifyPaymentAsync_ReturnsPending_WhenTransactionIsNotListedYet()
    {
        var (gateway, handler, reference) = await CreatePaymentAsync();
        handler.RespondWith(HttpStatusCode.OK, EmptyTransactionsResponse);

        var result = await gateway.VerifyPaymentAsync(reference);

        result.Status.Should().Be(PaymentStatus.Pending);
        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task VerifyPaymentAsync_ThrowsGatewayException_WhenLookupFails()
    {
        var (gateway, handler, reference) = await CreatePaymentAsync();
        handler.RespondWith(HttpStatusCode.InternalServerError, "{}");

        var act = () => gateway.VerifyPaymentAsync(reference);

        (await act.Should().ThrowAsync<Exception>()).Which.GetType().Name.Should().Be("PaymentGatewayException");
    }

    [Fact]
    public async Task RefundPaymentAsync_UsesRefundsScopeToken()
    {
        var (gateway, handler, reference) = await CreatePaymentAsync();
        handler
            .RespondWith(HttpStatusCode.OK, TransactionsResponse(reference, "Successful"))
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.OK, """[{"id":"rf_123","status":"Complete","completed":"2026-12-01T11:00:00Z"}]""");

        var result = await gateway.RefundPaymentAsync(PaymentRequestFactory.BuildRefund(request =>
        {
            request.TransactionReference = reference;
            request.Amount = 100m;
        }));

        result.Status.Should().Be(PaymentStatus.Refunded);
        result.Success.Should().BeTrue();
        result.RefundReference.Should().Be("rf_123");
        handler.RequestBodies[3].Should().Contain("scope=refunds");
        using var payload = JsonDocument.Parse(handler.RequestBodies[4]!);
        var refund = payload.RootElement[0];
        refund.GetProperty("transactionId").GetString().Should().Be("txn_123");
        refund.GetProperty("amount").GetProperty("value").GetDecimal().Should().Be(100m);
    }

    [Fact]
    public async Task RefundPaymentAsync_ReturnsFailure_WhenTransactionIsNotSuccessful()
    {
        var (gateway, handler, reference) = await CreatePaymentAsync();
        handler.RespondWith(HttpStatusCode.OK, TransactionsResponse(reference, "Pending"));

        var result = await gateway.RefundPaymentAsync(PaymentRequestFactory.BuildRefund(request =>
        {
            request.TransactionReference = reference;
            request.Amount = 100m;
        }));

        result.Status.Should().Be(PaymentStatus.Failed);
        handler.Requests.Should().HaveCount(3);
    }

    [Fact]
    public void DetectGatewayFromWebhook_ReturnsOzow_ForTransactionEvent()
    {
        using var document = JsonDocument.Parse("""
            {"type":"transaction.complete","timestamp":"2026-12-01T10:02:00Z","data":{"TransactionReference":"REF_123","Status":"Complete"}}
            """);

        GatewayExtractor.DetectGatewayFromWebhook(document.RootElement).Should().Be(PaymentGatewayType.Ozow);
        GatewayExtractor.ExtractReferenceFromWebhook(document.RootElement, PaymentGatewayType.Ozow)
            .Should().Be("REF_123");
    }
}
