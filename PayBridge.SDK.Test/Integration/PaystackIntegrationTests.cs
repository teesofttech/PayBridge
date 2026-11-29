using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayBridge.SDK.Application.Dtos;
using PayBridge.SDK.Enums;
using PayBridge.SDK.Test.Helpers;
using Xunit;

namespace PayBridge.SDK.Test.Integration;

[Trait("Category", "Integration")]
public class PaystackIntegrationTests : IntegrationTestBase
{
    private readonly PaystackGateway? _gateway;

    public PaystackIntegrationTests() : base("PAYSTACK_SECRET_KEY")
    {
        if (ShouldSkip)
            return;

        var secret = GetRequiredEnv("PAYSTACK_SECRET_KEY");
        if (!secret.StartsWith("sk_test_", StringComparison.Ordinal))
            throw new InvalidOperationException("PAYSTACK_SECRET_KEY must be a Paystack test secret key.");

        _gateway = new PaystackGateway(Options.Create(new PaymentGatewayConfig
        {
            Paystack = new PaystackConfig { SecretKey = secret }
        }), NullLogger<PaystackGateway>.Instance, new RealHttpClientFactory());
    }

    [SkippableFact]
    public async Task CreatePaymentAsync_ReturnsSandboxCheckout()
    {
        SkipIfMissingEnvVars();
        var result = await _gateway!.CreatePaymentAsync(PaymentRequestFactory.Build(request =>
        {
            request.Amount = 2500.50m;
            request.CustomerEmail = "sandbox@example.com";
            request.RedirectUrl = string.Empty;
        }));

        Assert.True(result.Success, result.Message);
        Assert.Equal(PaymentStatus.Pending, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.TransactionReference));
        Assert.True(Uri.TryCreate(result.CheckoutUrl, UriKind.Absolute, out var checkout));
        Assert.Equal("https", checkout.Scheme);
        Assert.Equal("checkout.paystack.com", checkout.Host);
    }

    [SkippableFact]
    public async Task VerifyPaymentAsync_ConfirmsKnownSuccessfulSandboxPayment()
    {
        SkipIfMissingEnvVars();
        var reference = Environment.GetEnvironmentVariable("PAYSTACK_SUCCESSFUL_TRANSACTION_REFERENCE");
        Skip.If(string.IsNullOrWhiteSpace(reference), "Requires a completed sandbox payment reference.");

        var result = await _gateway!.VerifyPaymentAsync(reference!);

        Assert.True(result.Success, result.Message);
        Assert.Equal(reference, result.TransactionReference);
        Assert.Equal(PaymentStatus.Successful, result.Status);
        Assert.Equal("NGN", result.Currency);
        Assert.True(result.Amount > 0);
    }
}
