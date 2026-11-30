using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using PayBridge.SDK.Application.Dtos.Request;
using PayBridge.SDK.Dtos.Request;
using PayBridge.SDK.Enums;
using PayBridge.SDK.Test.Helpers;
using Xunit;

namespace PayBridge.SDK.Test.Unit;

[Trait("Category", "Unit")]
public sealed class MTNMomoGatewayTests
{
    private const string TokenResponse = """{"access_token":"mtn-test-token","token_type":"Bearer","expires_in":3600}""";

    private static MTNMomoGateway BuildGateway(MockHttpMessageHandler handler, bool isSandbox = true)
    {
        var config = GatewayConfigFactory.BuildMtnMomo(isSandbox: isSandbox);
        return new MTNMomoGateway(
            config,
            new MockHttpClientFactory(handler),
            NullLogger<MTNMomoGateway>.Instance);
    }

    [Fact]
    public void GatewayType_ReturnsMtnMomo()
    {
        BuildGateway(new MockHttpMessageHandler()).GatewayType.Should().Be(PaymentGatewayType.MtnMomo);
    }

    [Fact]
    public async Task CreatePaymentAsync_RequestsTokenThenPostsRequestToPay()
    {
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.Accepted, "{}");
        var gateway = BuildGateway(handler);

        var result = await gateway.CreatePaymentAsync(PaymentRequestFactory.Build(request =>
        {
            request.Amount = 2500.5m;
            request.Currency = "EUR";
            request.CustomerPhone = "123456789012";
            request.Description = "Order 123";
            request.WebhookUrl = "https://merchant.example/webhooks/mtn";
        }));

        result.Success.Should().BeTrue();
        result.Status.Should().Be(PaymentStatus.Pending);
        result.TransactionReference.Should().Be(Guid.Parse(result.TransactionReference).ToString("D"));
        result.CheckoutUrl.Should().BeEmpty();
        result.Message.Should().Contain("approve");
        handler.Requests.Should().HaveCount(2);
        handler.Requests[0].RequestUri!.AbsolutePath.Should().Be("/collection/token/");
        handler.Requests[1].RequestUri!.AbsolutePath.Should().Be("/collection/v1_0/requesttopay");
        handler.Requests[1].Method.Should().Be(HttpMethod.Post);
        handler.Requests[0].Headers.Authorization!.Scheme.Should().Be("Basic");
        handler.Requests[0].Headers.Authorization!.Parameter.Should().Be(
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("test_api_user:test_api_key")));
        handler.Requests[1].Headers.Authorization!.Scheme.Should().Be("Bearer");
        handler.Requests[1].Headers.Authorization!.Parameter.Should().Be("mtn-test-token");
        handler.Requests[1].Headers.GetValues("Ocp-Apim-Subscription-Key").Should().ContainSingle()
            .Which.Should().Be("test_collection_subscription_key");
        handler.Requests[1].Headers.GetValues("X-Target-Environment").Should().ContainSingle()
            .Which.Should().Be("sandbox");
        handler.Requests[1].Headers.GetValues("X-Reference-Id").Should().ContainSingle()
            .Which.Should().Be(result.TransactionReference);
        handler.Requests[1].Headers.GetValues("X-Callback-Url").Should().ContainSingle()
            .Which.Should().Be("https://merchant.example/webhooks/mtn");

        using var payload = JsonDocument.Parse(handler.RequestBodies[1]!);
        var root = payload.RootElement;
        root.GetProperty("amount").GetString().Should().Be("2500.5");
        root.GetProperty("currency").GetString().Should().Be("EUR");
        root.GetProperty("externalId").GetString().Should().Be(result.TransactionReference);
        root.GetProperty("payer").GetProperty("partyIdType").GetString().Should().Be("MSISDN");
        root.GetProperty("payer").GetProperty("partyId").GetString().Should().Be("123456789012");
        root.GetProperty("payerMessage").GetString().Should().Be("Order 123");
        root.GetProperty("payeeNote").GetString().Should().Be("Order 123");
    }

    [Fact]
    public async Task CreatePaymentAsync_UsesLiveHostAndConfiguredTargetEnvironment()
    {
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.Accepted, "{}");
        var gateway = BuildGateway(handler, isSandbox: false);

        await gateway.CreatePaymentAsync(PaymentRequestFactory.Build(request => request.Currency = "NGN"));

        handler.Requests[0].RequestUri!.Host.Should().Be("momodeveloper.mtn.com");
        handler.Requests[1].RequestUri!.Host.Should().Be("momodeveloper.mtn.com");
        handler.Requests[1].Headers.GetValues("X-Target-Environment").Should().ContainSingle()
            .Which.Should().Be("mtnnigeria");
    }

    [Fact]
    public async Task CreatePaymentAsync_CachesTokenUntilExpiry()
    {
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.Accepted, "{}")
            .RespondWith(HttpStatusCode.Accepted, "{}");
        var gateway = BuildGateway(handler);
        var request = PaymentRequestFactory.Build(request => request.Currency = "EUR");

        await gateway.CreatePaymentAsync(request);
        await gateway.CreatePaymentAsync(request);

        handler.Requests.Should().HaveCount(3);
        handler.Requests.Count(request => request.RequestUri!.AbsolutePath == "/collection/token/")
            .Should().Be(1);
    }

    [Fact]
    public async Task CreatePaymentAsync_ReturnsFailure_WhenMtnDoesNotAcceptRequest()
    {
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.BadRequest, "{}");
        var gateway = BuildGateway(handler);

        var result = await gateway.CreatePaymentAsync(PaymentRequestFactory.Build());

        result.Success.Should().BeFalse();
        result.Status.Should().Be(PaymentStatus.Failed);
        result.GatewayResponse["httpStatus"].Should().Be("400");
    }

    [Theory]
    [InlineData("SUCCESSFUL", PaymentStatus.Successful, true)]
    [InlineData("PENDING", PaymentStatus.Pending, false)]
    [InlineData("FAILED", PaymentStatus.Failed, false)]
    [InlineData("CANCELLED", PaymentStatus.Cancelled, false)]
    public async Task VerifyPaymentAsync_MapsProviderStatus(
        string providerStatus,
        PaymentStatus expectedStatus,
        bool expectedSuccess)
    {
        var reference = Guid.NewGuid().ToString("D");
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.OK,
                $$"""{"status":"{{providerStatus}}","amount":"2500.50","currency":"EUR","externalId":"{{reference}}","financialTransactionId":"123456"}""");
        var gateway = BuildGateway(handler);

        var result = await gateway.VerifyPaymentAsync(reference);

        result.Success.Should().Be(expectedSuccess);
        result.Status.Should().Be(expectedStatus);
        result.TransactionReference.Should().Be(reference);
        result.Amount.Should().Be(2500.50m);
        result.Currency.Should().Be("EUR");
        result.PaymentMethod.Should().Be("Mobile Money");
        result.Metadata["externalId"].Should().Be(reference);
        result.GatewayResponse["financialTransactionId"].Should().Be("123456");
        handler.Requests[1].Method.Should().Be(HttpMethod.Get);
        handler.Requests[1].RequestUri!.AbsolutePath.Should().Be($"/collection/v1_0/requesttopay/{reference}");
    }

    [Fact]
    public async Task VerifyPaymentAsync_ReturnsFailure_WhenStatusRequestFails()
    {
        var reference = Guid.NewGuid().ToString("D");
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.NotFound, "{}");
        var gateway = BuildGateway(handler);

        var result = await gateway.VerifyPaymentAsync(reference);

        result.Success.Should().BeFalse();
        result.Status.Should().Be(PaymentStatus.Failed);
        result.TransactionReference.Should().Be(reference);
    }

    [Fact]
    public async Task VerifyPaymentAsync_RejectsNonUuidReferenceBeforeHttpRequest()
    {
        var handler = new MockHttpMessageHandler();
        var gateway = BuildGateway(handler);

        var act = () => gateway.VerifyPaymentAsync("not-a-uuid");

        await act.Should().ThrowAsync<ArgumentException>()
            .WithParameterName("transactionReference");
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task CreatePaymentAsync_RejectsMissingPayerPhoneBeforeHttpRequest()
    {
        var handler = new MockHttpMessageHandler();
        var gateway = BuildGateway(handler);

        var act = () => gateway.CreatePaymentAsync(PaymentRequestFactory.Build(request => request.CustomerPhone = " "));

        await act.Should().ThrowAsync<ArgumentException>().WithParameterName("request");
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task RefundPaymentAsync_ThrowsNotSupportedExceptionWithoutHttpRequest()
    {
        var handler = new MockHttpMessageHandler();
        var gateway = BuildGateway(handler);

        var act = () => gateway.RefundPaymentAsync(PaymentRequestFactory.BuildRefund());

        await act.Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*Collection refunds are not supported*");
        handler.Requests.Should().BeEmpty();
    }
}
