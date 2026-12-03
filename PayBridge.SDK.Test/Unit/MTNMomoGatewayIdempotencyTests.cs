using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using PayBridge.SDK.Dtos.Request;
using PayBridge.SDK.Enums;
using PayBridge.SDK.Test.Helpers;
using Xunit;

namespace PayBridge.SDK.Test.Unit;

[Trait("Category", "Unit")]
public sealed class MTNMomoGatewayIdempotencyTests
{
    private const string TokenResponse = """{"access_token":"mtn-test-token","token_type":"Bearer","expires_in":3600}""";

    private static MTNMomoGateway BuildGateway(MockHttpMessageHandler handler) =>
        new(
            GatewayConfigFactory.BuildMtnMomo(),
            new MockHttpClientFactory(handler),
            NullLogger<MTNMomoGateway>.Instance);

    private static MockHttpMessageHandler AcceptingHandler() =>
        new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.Accepted, "{}");

    private static async Task<string> CreateWithKeyAsync(string? idempotencyKey)
    {
        var result = await BuildGateway(AcceptingHandler()).CreatePaymentAsync(
            PaymentRequestFactory.Build(request => request.IdempotencyKey = idempotencyKey));
        return result.TransactionReference;
    }

    [Fact]
    public async Task CreatePaymentAsync_SendsSameReferenceId_ForSameIdempotencyKey()
    {
        var first = await CreateWithKeyAsync("order-123");
        var secondHandler = AcceptingHandler();

        var second = await BuildGateway(secondHandler).CreatePaymentAsync(
            PaymentRequestFactory.Build(request => request.IdempotencyKey = "order-123"));

        second.TransactionReference.Should().Be(first);
        secondHandler.Requests[1].Headers.GetValues("X-Reference-Id").Should().ContainSingle()
            .Which.Should().Be(first);
    }

    [Fact]
    public async Task CreatePaymentAsync_SendsVersion4Uuid_ForIdempotencyKey()
    {
        var reference = await CreateWithKeyAsync("order-123");

        Guid.TryParse(reference, out _).Should().BeTrue();
        reference[14].Should().Be('4');
        reference[19].Should().BeOneOf('8', '9', 'a', 'b');
    }

    [Fact]
    public async Task CreatePaymentAsync_SendsDifferentReferenceIds_ForDifferentKeys()
    {
        (await CreateWithKeyAsync("order-123")).Should().NotBe(await CreateWithKeyAsync("order-124"));
    }

    [Fact]
    public async Task CreatePaymentAsync_SendsRandomReferenceIds_WithoutKey()
    {
        (await CreateWithKeyAsync(null)).Should().NotBe(await CreateWithKeyAsync(null));
    }

    [Fact]
    public async Task CreatePaymentAsync_ReturnsPending_WhenMtnReportsDuplicateReferenceForRetriedKey()
    {
        var expectedReference = await CreateWithKeyAsync("order-123");
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.Conflict, """{"code":"RESOURCE_ALREADY_EXIST"}""");

        var result = await BuildGateway(handler).CreatePaymentAsync(
            PaymentRequestFactory.Build(request => request.IdempotencyKey = "order-123"));

        result.Success.Should().BeTrue();
        result.Status.Should().Be(PaymentStatus.Pending);
        result.TransactionReference.Should().Be(expectedReference);
    }

    [Fact]
    public async Task CreatePaymentAsync_ReturnsFailure_WhenMtnReportsConflictWithoutKey()
    {
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.Conflict, "{}");

        var result = await BuildGateway(handler).CreatePaymentAsync(PaymentRequestFactory.Build());

        result.Success.Should().BeFalse();
        result.Status.Should().Be(PaymentStatus.Failed);
    }
}
