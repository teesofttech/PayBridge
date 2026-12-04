using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayBridge.SDK.Dtos.Response;
using PayBridge.SDK.Enums;
using PayBridge.SDK.Test.Helpers;
using Xunit;

namespace PayBridge.SDK.Test.Unit;

[Trait("Category", "Unit")]
public class StripeGatewayRefundTests
{
    [Theory]
    [InlineData("pending", PaymentStatus.Pending, true)]
    [InlineData("requires_action", PaymentStatus.Pending, true)]
    [InlineData("succeeded", PaymentStatus.Refunded, true)]
    [InlineData("failed", PaymentStatus.Failed, false)]
    [InlineData("canceled", PaymentStatus.Cancelled, false)]
    [InlineData("new-provider-state", PaymentStatus.Pending, true)]
    [InlineData(null, PaymentStatus.Pending, true)]
    public async Task RefundPaymentAsync_maps_refund_object_status(
        string? providerStatus,
        PaymentStatus expectedStatus,
        bool expectedSuccess)
    {
        var body = new Dictionary<string, object> { ["id"] = "re_test", ["amount"] = 1250 };
        if (providerStatus is not null)
        {
            body["status"] = providerStatus;
        }

        var (result, handler) = await RefundAsync(HttpStatusCode.OK, JsonSerializer.Serialize(body));

        result.Status.Should().Be(expectedStatus);
        result.Success.Should().Be(expectedSuccess);
        result.RefundReference.Should().Be("re_test");
        result.TransactionReference.Should().Be("STRIPE_MERCHANT_REF");
        result.Amount.Should().Be(12.50m);
        if (providerStatus == "requires_action")
        {
            result.Message.Should().Contain("requires action");
        }

        handler.Requests.Should().HaveCount(2);
        handler.Requests[1].Method.Should().Be(HttpMethod.Post);
        handler.Requests[1].RequestUri!.AbsolutePath.Should().Be("/v1/refunds");
        handler.RequestBodies[1].Should().Contain("payment_intent=pi_test").And.Contain("amount=1250");
    }

    [Fact]
    public async Task RefundPaymentAsync_maps_provider_rejection_to_failed()
    {
        var (result, _) = await RefundAsync(HttpStatusCode.BadRequest,
            """{"error":{"message":"Refund amount exceeds the charge"}}""");

        result.Success.Should().BeFalse();
        result.Status.Should().Be(PaymentStatus.Failed);
        result.Message.Should().Be("Refund amount exceeds the charge");
    }

    private static async Task<(RefundResponse Result, MockHttpMessageHandler Handler)> RefundAsync(
        HttpStatusCode statusCode,
        string body)
    {
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, """{"data":[{"payment_intent":"pi_test"}]}""")
            .RespondWith(statusCode, body);
        var gateway = new StripeGateway(
            Options.Create(GatewayConfigFactory.BuildStripe()),
            NullLogger<StripeGateway>.Instance,
            new MockHttpClientFactory(handler));

        var result = await gateway.RefundPaymentAsync(PaymentRequestFactory.BuildRefund(request =>
        {
            request.Amount = 12.50m;
            request.TransactionReference = "STRIPE_MERCHANT_REF";
        }));
        return (result, handler);
    }
}
