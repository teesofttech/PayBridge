using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using PayBridge.SDK.Application.Dtos;
using PayBridge.SDK.Enums;
using PayBridge.SDK.Test.Helpers;
using Xunit;

namespace PayBridge.SDK.Test.Unit;

[Trait("Category", "Unit")]
public sealed class OzowGatewayRefundTests
{
    private const string TokenResponse = """{"access_token":"ozow-test-token","token_type":"Bearer","expires_in":3600}""";
    private const string PaymentCreatedResponse = """{"id":"pay_123","redirectUrl":"https://pay.ozow.com/checkout/pay_123","status":"Created"}""";
    private const string RefundCreatedResponse = """[{"id":"rf_123","status":"Pending","requested":"2026-12-01T10:00:00Z"}]""";

    private static OzowGateway BuildGateway(MockHttpMessageHandler handler) =>
        new(
            new PaymentGatewayConfig
            {
                Ozow = new OzowConfig
                {
                    ClientId = "test_client_id",
                    ClientSecret = "test_client_secret",
                    SiteCode = "TST-TST-001",
                    IsSandbox = true
                }
            },
            new MockHttpClientFactory(handler),
            NullLogger<OzowGateway>.Instance);

    private static string TransactionsResponse(string merchantReference) =>
        JsonSerializer.Serialize(new
        {
            results = new[]
            {
                new
                {
                    id = "txn_123",
                    merchantReference,
                    status = "Successful",
                    amount = new { currency = "ZAR", value = 5000.00m }
                }
            },
            meta = new { totalPages = 1 }
        });

    private static async Task<(OzowGateway Gateway, MockHttpMessageHandler Handler, string Reference)> CreatePaidTransactionAsync()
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
    public async Task RefundPaymentAsync_SendsDistinctIdempotencyKeys_ForPartialRefundsWithoutCallerKey()
    {
        var (gateway, handler, reference) = await CreatePaidTransactionAsync();
        handler
            .RespondWith(HttpStatusCode.OK, TransactionsResponse(reference))
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.OK, RefundCreatedResponse)
            .RespondWith(HttpStatusCode.OK, TransactionsResponse(reference))
            .RespondWith(HttpStatusCode.OK, RefundCreatedResponse);

        var first = await gateway.RefundPaymentAsync(PaymentRequestFactory.BuildRefund(request =>
        {
            request.TransactionReference = reference;
            request.Amount = 1000m;
        }));
        var second = await gateway.RefundPaymentAsync(PaymentRequestFactory.BuildRefund(request =>
        {
            request.TransactionReference = reference;
            request.Amount = 1500m;
        }));

        first.Status.Should().Be(PaymentStatus.Pending);
        second.Status.Should().Be(PaymentStatus.Pending);
        var refundPosts = handler.Requests
            .Where(request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/refunds"))
            .ToList();
        refundPosts.Should().HaveCount(2);
        var firstKey = refundPosts[0].Headers.GetValues("Idempotency-Key").Single();
        var secondKey = refundPosts[1].Headers.GetValues("Idempotency-Key").Single();
        firstKey.Should().StartWith($"{reference}-refund-");
        secondKey.Should().StartWith($"{reference}-refund-");
        secondKey.Should().NotBe(firstKey);
    }

    [Fact]
    public async Task RefundPaymentAsync_SendsCallerIdempotencyKey_WhenSupplied()
    {
        var (gateway, handler, reference) = await CreatePaidTransactionAsync();
        handler
            .RespondWith(HttpStatusCode.OK, TransactionsResponse(reference))
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.OK, RefundCreatedResponse);

        await gateway.RefundPaymentAsync(PaymentRequestFactory.BuildRefund(request =>
        {
            request.TransactionReference = reference;
            request.Amount = 1000m;
            request.IdempotencyKey = "refund-order-123-1";
        }));

        handler.LastRequest!.Headers.GetValues("Idempotency-Key").Should().ContainSingle()
            .Which.Should().Be("refund-order-123-1");
    }
}
