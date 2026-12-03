using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using PayBridge.SDK.Test.Helpers;
using Xunit;

namespace PayBridge.SDK.Test.Unit;

[Trait("Category", "Unit")]
public sealed class MTNMomoGatewayMsisdnTests
{
    private const string TokenResponse = """{"access_token":"mtn-test-token","token_type":"Bearer","expires_in":3600}""";

    private static MTNMomoGateway BuildGateway(MockHttpMessageHandler handler) =>
        new(
            GatewayConfigFactory.BuildMtnMomo(),
            new MockHttpClientFactory(handler),
            NullLogger<MTNMomoGateway>.Instance);

    [Theory]
    [InlineData("+2348000000000", "2348000000000")]
    [InlineData("+234 800 000 0000", "2348000000000")]
    [InlineData("+234-800-000-0000", "2348000000000")]
    [InlineData("00233241234567", "233241234567")]
    [InlineData("(233) 24.123.4567", "233241234567")]
    [InlineData("46733123454", "46733123454")]
    public async Task CreatePaymentAsync_SendsDigitsOnlyMsisdn(string phone, string expected)
    {
        var handler = new MockHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TokenResponse)
            .RespondWith(HttpStatusCode.Accepted, "{}");

        await BuildGateway(handler).CreatePaymentAsync(
            PaymentRequestFactory.Build(request => request.CustomerPhone = phone));

        using var payload = JsonDocument.Parse(handler.RequestBodies[1]!);
        payload.RootElement.GetProperty("payer").GetProperty("partyId").GetString().Should().Be(expected);
    }

    [Theory]
    [InlineData("not-a-number")]
    [InlineData("234+8000000000")]
    [InlineData("1234567")]
    [InlineData("1234567890123456")]
    public async Task CreatePaymentAsync_RejectsInvalidMsisdnBeforeHttpRequest(string phone)
    {
        var handler = new MockHttpMessageHandler();

        var act = () => BuildGateway(handler).CreatePaymentAsync(
            PaymentRequestFactory.Build(request => request.CustomerPhone = phone));

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*MSISDN*");
        handler.Requests.Should().BeEmpty();
    }
}
