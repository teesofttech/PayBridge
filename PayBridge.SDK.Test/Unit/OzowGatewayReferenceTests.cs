using System.Globalization;
using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using PayBridge.SDK.Application.Dtos;
using PayBridge.SDK.Enums;
using PayBridge.SDK.Test.Helpers;
using Xunit;

namespace PayBridge.SDK.Test.Unit;

[Trait("Category", "Unit")]
public sealed class OzowGatewayReferenceTests
{
    private const string TokenResponse = """{"access_token":"ozow-test-token","token_type":"Bearer","expires_in":3600}""";
    private const string PaymentCreatedResponse = """{"id":"pay_123","redirectUrl":"https://pay.ozow.com/checkout/pay_123","status":"Created"}""";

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

    [Fact]
    public async Task CreatePaymentAsync_ReturnsDatedReferenceWithGatewayPrefix()
    {
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.OK, PaymentCreatedResponse);
        var before = DateTimeOffset.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        var result = await BuildGateway(handler).CreatePaymentAsync(
            PaymentRequestFactory.Build(request => request.Currency = "ZAR"));

        var after = DateTimeOffset.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        result.Success.Should().BeTrue();
        result.TransactionReference.Should().StartWith("OZ_");
        result.TransactionReference.Substring(3, 8).Should().BeOneOf(before, after);
        result.TransactionReference.Should().HaveLength(43);
    }

    [Theory]
    [InlineData("OZ20261201abcdef")]
    [InlineData("OZ_2026130100000000000000000000000000000000")]
    [InlineData("OZ_2026")]
    [InlineData("PS_20261201abcdef")]
    public async Task VerifyPaymentAsync_RejectsInvalidReferenceWithoutHttpRequest(string reference)
    {
        var handler = new MockHttpMessageHandler();

        var result = await BuildGateway(handler).VerifyPaymentAsync(reference);

        result.Status.Should().Be(PaymentStatus.Failed);
        handler.Requests.Should().BeEmpty();
    }
}
