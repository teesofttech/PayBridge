using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PayBridge.SDK;
using PayBridge.SDK.Application.Dtos.Request;
using PayBridge.SDK.Dtos.Request;
using PayBridge.SDK.Dtos.Response;
using PayBridge.SDK.Enums;
using PayBridge.SDK.Interfaces;

var smoke = args.Contains("--smoke", StringComparer.Ordinal);
var builder = WebApplication.CreateBuilder(args.Where(arg => arg != "--smoke").ToArray());
var connectionString = $"Data Source=paybridge-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
await using var keepAlive = new SqliteConnection(connectionString);
await keepAlive.OpenAsync();

// Keep the sample entirely local, even when provider credentials are set in the environment.
builder.Services.AddPayBridge(new ConfigurationBuilder().Build());
builder.Services.AddDbContext<PayBridgeDbContext>(options => options.UseSqlite(connectionString));
builder.Services.AddSingleton<IPaymentGateway, DemoGateway>();

await using var app = builder.Build();
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<PayBridgeDbContext>().Database.EnsureCreatedAsync();
}

if (smoke)
{
    await VerifyPackagedSdkAsync(app.Services);
    return;
}

app.MapGet("/", () => "PayBridge mock checkout. POST /payments, then GET /payments/{transactionReference}.");
app.MapPost("/payments", async (IPaymentService payments) => await CreatePaymentAsync(payments));
app.MapGet("/payments/{reference}", async (string reference, IPaymentService payments) =>
{
    var verified = await payments.VerifyPaymentAsync(reference, PaymentGatewayType.Paystack);
    return verified.Success ? Results.Ok(verified) : Results.NotFound();
});
await app.RunAsync("http://127.0.0.1:5080");

static Task<PaymentResponse> CreatePaymentAsync(IPaymentService payments) =>
    payments.CreatePaymentAsync(new PaymentRequest
    {
        Amount = 2500.50m,
        Currency = "NGN",
        CustomerEmail = "demo@example.invalid",
        Description = "Sample order"
    }, PaymentGatewayType.Paystack);

static async Task VerifyPackagedSdkAsync(IServiceProvider services)
{
    var configuration = new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?>
        {
            ["ConnectionStrings:PayBridgeDbContext"] = "Server=localhost;Database=paybridge"
        }).Build();
    var sqlServerBuilder = Host.CreateApplicationBuilder();
    sqlServerBuilder.Services.AddDBRepository(configuration, "SqlServer");
    using var sqlServerHost = sqlServerBuilder.Build();
    using var databaseScope = sqlServerHost.Services.CreateScope();
    if (!databaseScope.ServiceProvider.GetRequiredService<PayBridgeDbContext>().Database.IsSqlServer())
    {
        throw new InvalidOperationException("The package failed to register the SQL Server repository.");
    }

    PaymentResponse created;
    await using (var scope = services.CreateAsyncScope())
    {
        created = await CreatePaymentAsync(scope.ServiceProvider.GetRequiredService<IPaymentService>());
    }

    await using var verificationScope = services.CreateAsyncScope();
    var payments = verificationScope.ServiceProvider.GetRequiredService<IPaymentService>();
    var verified = await payments.VerifyPaymentAsync(created.TransactionReference);
    var transactions = verificationScope.ServiceProvider.GetRequiredService<ITransactionRepository>();
    var stored = await transactions.GetByReferenceAsync(created.TransactionReference);
    if (!created.Success || created.Status != PaymentStatus.Pending || !verified.Success ||
        verified.Status != PaymentStatus.Successful || verified.Amount != 2500.50m ||
        verified.Currency != "NGN" || stored?.Status != PaymentStatus.Successful)
    {
        throw new InvalidOperationException("The packaged SDK did not complete and persist the demo payment.");
    }

    Console.WriteLine("PayBridge package smoke test passed.");
}

sealed class DemoGateway : IPaymentGateway
{
    private readonly ConcurrentDictionary<string, (decimal Amount, string Currency)> payments = new();

    // The mock stands in for Paystack in this sample only. No provider requests are made.
    public PaymentGatewayType GatewayType => PaymentGatewayType.Paystack;

    public Task<PaymentResponse> CreatePaymentAsync(PaymentRequest request)
    {
        var reference = $"MOCK-{Guid.NewGuid():N}";
        payments[reference] = (request.Amount, request.Currency);
        return Task.FromResult(new PaymentResponse
        {
            Success = true,
            TransactionReference = reference,
            Status = PaymentStatus.Pending
        });
    }

    public Task<VerificationResponse> VerifyPaymentAsync(string transactionReference)
    {
        var found = payments.TryGetValue(transactionReference, out var payment);
        return Task.FromResult(new VerificationResponse
        {
            Success = found,
            TransactionReference = transactionReference,
            Amount = payment.Amount,
            Currency = payment.Currency ?? string.Empty,
            Status = found ? PaymentStatus.Successful : PaymentStatus.Failed,
            PaymentDate = DateTime.UtcNow
        });
    }

    public Task<RefundResponse> RefundPaymentAsync(RefundRequest request) =>
        Task.FromResult(new RefundResponse { Message = "Refunds are outside this local example." });
}
