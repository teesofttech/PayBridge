using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayBridge.SDK;
using PayBridge.SDK.Application.Dtos;
using PayBridge.SDK.Dtos.Request;
using PayBridge.SDK.Enums;

const decimal expectedAmount = 2500.50m;
const string expectedCurrency = "NGN";

if (args is not ["create", _] and not ["verify", _])
{
    Console.Error.WriteLine("Usage: create <test-email> or verify <transaction-reference>");
    return 2;
}

var key = Environment.GetEnvironmentVariable("PAYSTACK_SECRET_KEY");
if (string.IsNullOrWhiteSpace(key) || !key.StartsWith("sk_test_", StringComparison.Ordinal))
{
    Console.Error.WriteLine("Set PAYSTACK_SECRET_KEY to a Paystack test secret key.");
    return 2;
}

using var services = new ServiceCollection().AddHttpClient().BuildServiceProvider();
var gateway = new PaystackGateway(
    Options.Create(new PaymentGatewayConfig { Paystack = new PaystackConfig { SecretKey = key } }),
    NullLogger<PaystackGateway>.Instance,
    services.GetRequiredService<IHttpClientFactory>());

if (args[0] == "create")
{
    var payment = await gateway.CreatePaymentAsync(new PaymentRequest
    {
        Amount = expectedAmount,
        Currency = expectedCurrency,
        CustomerEmail = args[1]
    });

    if (!payment.Success)
    {
        Console.Error.WriteLine(payment.Message);
        return 1;
    }

    if (!Uri.TryCreate(payment.CheckoutUrl, UriKind.Absolute, out var checkout)
        || checkout.Scheme != Uri.UriSchemeHttps || checkout.Host != "checkout.paystack.com"
        || string.IsNullOrWhiteSpace(payment.TransactionReference))
    {
        Console.Error.WriteLine("Paystack did not return a hosted checkout URL and transaction reference.");
        return 1;
    }

    Console.WriteLine($"Checkout: {checkout}");
    Console.WriteLine($"Transaction reference: {payment.TransactionReference}");
    return 0;
}

var verification = await gateway.VerifyPaymentAsync(args[1]);
if (!verification.Success || verification.Status != PaymentStatus.Successful
    || verification.Amount != expectedAmount || verification.Currency != expectedCurrency)
{
    Console.Error.WriteLine($"Payment could not be confirmed: {verification.Status}, {verification.Message}");
    return 1;
}

Console.WriteLine($"Verified {verification.TransactionReference}: {expectedCurrency} {expectedAmount:0.00}");
return 0;
