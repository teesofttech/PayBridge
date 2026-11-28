using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayBridge.SDK.Application.Dtos;
using PayBridge.SDK.Test.Helpers;
using Xunit;

namespace PayBridge.SDK.Test.Integration;

/// <summary>
/// Opt-in Flutterwave sandbox refund test. Use a dedicated, successful sandbox
/// transaction that can be refunded exactly once; never provide live credentials.
/// </summary>
[Trait("Category", "Integration")]
public class FlutterwaveRefundIntegrationTests : IntegrationTestBase
{
    private readonly FlutterwaveGateway? _gateway;
    private readonly string? _transactionReference;
    private readonly decimal _amount;

    public FlutterwaveRefundIntegrationTests()
        : base(
            "FLUTTERWAVE_SECRET_KEY",
            "FLUTTERWAVE_REFUND_TRANSACTION_REFERENCE",
            "FLUTTERWAVE_REFUND_AMOUNT")
    {
        if (ShouldSkip)
        {
            return;
        }

        var secretKey = GetRequiredEnv("FLUTTERWAVE_SECRET_KEY");
        if (!secretKey.StartsWith("FLWSECK_TEST-", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "FLUTTERWAVE_SECRET_KEY must be a Flutterwave test-mode secret key.");
        }

        _transactionReference = GetRequiredEnv("FLUTTERWAVE_REFUND_TRANSACTION_REFERENCE");
        if (!decimal.TryParse(
                GetRequiredEnv("FLUTTERWAVE_REFUND_AMOUNT"),
                System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture,
                out _amount) || _amount <= 0)
        {
            throw new InvalidOperationException(
                "FLUTTERWAVE_REFUND_AMOUNT must be a positive decimal.");
        }
        var config = new PaymentGatewayConfig
        {
            FlutterwaveConfig = new FlutterwaveConfig
            {
                SecretKey = secretKey
            }
        };
        _gateway = new FlutterwaveGateway(
            Options.Create(config),
            NullLogger<FlutterwaveGateway>.Instance,
            new RealHttpClientFactory());
    }

    [SkippableFact]
    public async Task RefundPaymentAsync_RefundsDedicatedSandboxTransaction()
    {
        SkipIfMissingEnvVars();

        var result = await _gateway!.RefundPaymentAsync(
            PaymentRequestFactory.BuildRefund(request =>
            {
                request.TransactionReference = _transactionReference!;
                request.Amount = _amount;
                request.Reason = "requested_by_customer";
            }));

        result.Success.Should().BeTrue("the sandbox should accept the refund");
        result.RefundReference.Should().NotBeNullOrWhiteSpace();
        result.Amount.Should().Be(_amount);
    }
}
