using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayBridge.SDK.Dtos.Response;
using PayBridge.SDK.Entities;
using PayBridge.SDK.Enums;
using PayBridge.SDK.Interfaces;
using Xunit;

namespace PayBridge.SDK.Test.Integration;

[Trait("Category", "DatabaseIntegration")]
public class DatabaseProviderIntegrationTests
{
    private const string FirstMigration = "20250525015225_SetupDB";
    private const string ProviderVariable = "PAYBRIDGE_TEST_DATABASE_PROVIDER";
    private const string ConnectionVariable = "PAYBRIDGE_TEST_DATABASE_CONNECTION";

    [SkippableFact]
    public async Task Repositories_preserve_money_timestamps_and_refund_invariants()
    {
        var (provider, connectionString) = ReadConfiguration();
        await WaitForDatabaseAsync(provider, connectionString);

        using var services = CreateServices(provider, provider == "SqlServer"
            ? NewSqlServerDatabase(connectionString)
            : connectionString);
        var createdAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var payment = NewPayment(createdAt);

        await using (var scope = services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<PayBridgeDbContext>();
            if (provider == "SqlServer")
            {
                await context.Database.MigrateAsync();
            }
            else
            {
                await context.Database.EnsureCreatedAsync();
            }

            var transactions = scope.ServiceProvider.GetRequiredService<ITransactionRepository>();
            await transactions.CreateAsync(payment);

            // Unique idempotency indexes must allow multiple unkeyed records.
            await transactions.CreateAsync(NewPayment(createdAt, withKey: false));
            await transactions.CreateAsync(NewPayment(createdAt, withKey: false));
        }

        await using (var scope = services.CreateAsyncScope())
        {
            var transactions = scope.ServiceProvider.GetRequiredService<ITransactionRepository>();
            var stored = await transactions.GetByReferenceAsync(payment.TransactionReference);
            Assert.NotNull(stored);
            Assert.Equal(100.01m, stored.Amount);
            Assert.Equal(createdAt, stored.CreatedAt);
            Assert.Equal(payment.Id, (await transactions.GetByIdempotencyKeyAsync(payment.IdempotencyKey!))?.Id);

            stored.Status = PaymentStatus.Successful;
            stored.CompletedAt = createdAt.AddMinutes(1);
            await transactions.UpdateAsync(stored);
        }

        await using (var scope = services.CreateAsyncScope())
        {
            var transactions = scope.ServiceProvider.GetRequiredService<ITransactionRepository>();
            var duplicate = NewPayment(createdAt);
            duplicate.IdempotencyKey = payment.IdempotencyKey;
            await Assert.ThrowsAsync<DbUpdateException>(() => transactions.CreateAsync(duplicate));
        }

        var attempts = Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var scope = services.CreateAsyncScope();
            var refunds = scope.ServiceProvider.GetRequiredService<IRefundRepository>();
            return await refunds.TryReserveAsync(NewRefund(payment, 60.02m), payment.Amount);
        });
        Assert.Single(await Task.WhenAll(attempts), accepted => accepted);

        await using (var scope = services.CreateAsyncScope())
        {
            var refunds = scope.ServiceProvider.GetRequiredService<IRefundRepository>();
            var partial = Assert.Single(await refunds.GetByPaymentReferenceAsync(payment.TransactionReference));
            Assert.Equal(60.02m, partial.Amount);
            Assert.Equal(partial.Id, (await refunds.GetByIdempotencyKeyAsync(partial.IdempotencyKey!))?.Id);
            await FinalizeAsync(refunds, partial, createdAt.AddMinutes(2));

            var remainder = NewRefund(payment, 39.99m);
            Assert.True(await refunds.TryReserveAsync(remainder, payment.Amount));
            await FinalizeAsync(refunds, remainder, createdAt.AddMinutes(3));
        }

        await using (var scope = services.CreateAsyncScope())
        {
            var transactions = scope.ServiceProvider.GetRequiredService<ITransactionRepository>();
            var stored = await transactions.GetByReferenceAsync(payment.TransactionReference);
            Assert.NotNull(stored);
            Assert.Equal(PaymentStatus.Refunded, stored.Status);
            Assert.Equal(createdAt.AddMinutes(1), stored.CompletedAt);

            var refunds = scope.ServiceProvider.GetRequiredService<IRefundRepository>();
            var confirmed = (await refunds.GetByPaymentReferenceAsync(payment.TransactionReference)).ToArray();
            Assert.Equal(2, confirmed.Length);
            Assert.Equal(100.01m, confirmed.Sum(refund => refund.Amount));
            Assert.All(confirmed, refund => Assert.Equal(PaymentStatus.Refunded, refund.Status));
            Assert.Contains(confirmed, refund => refund.ProcessedAt == createdAt.AddMinutes(3));

            var duplicate = NewRefund(payment, 1m);
            duplicate.IdempotencyKey = confirmed[0].IdempotencyKey;
            await Assert.ThrowsAsync<DbUpdateException>(() => refunds.CreateAsync(duplicate));
        }
    }

    [SkippableFact]
    public async Task SqlServer_upgrades_the_v1_schema_and_can_roll_back_without_losing_rows()
    {
        var (provider, connectionString) = ReadConfiguration();
        Skip.IfNot(provider == "SqlServer", "The checked-in migration history targets SQL Server.");
        await WaitForDatabaseAsync(provider, connectionString);

        using var services = CreateServices(provider, NewSqlServerDatabase(connectionString));
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayBridgeDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(FirstMigration);

        const string id = "v1-payment";
        const string reference = "v1-reference";
        const decimal amount = 52.17m;
        var createdAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO Transactions
                (Id, TransactionReference, Amount, Currency, CustomerEmail, CustomerName,
                 Status, Gateway, GatewayResponse, CreatedAt)
            VALUES ({id}, {reference}, {amount}, {"GBP"}, {"fixture@example.invalid"}, {"Fixture"},
                    {(int)PaymentStatus.Successful}, {(int)PaymentGatewayType.Paystack}, {"{}"}, {createdAt})
            """);

        await migrator.MigrateAsync();
        var transactions = scope.ServiceProvider.GetRequiredService<ITransactionRepository>();
        var upgraded = await transactions.GetByReferenceAsync(reference);
        Assert.NotNull(upgraded);
        Assert.Equal(amount, upgraded.Amount);
        Assert.Equal(createdAt, upgraded.CreatedAt);
        Assert.Null(upgraded.IdempotencyKey);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());

        db.ChangeTracker.Clear();
        await migrator.MigrateAsync(FirstMigration);
        Assert.Equal(amount, await db.Database.SqlQuery<decimal>(
            $"SELECT Amount AS Value FROM Transactions WHERE Id = {id}").SingleAsync());
    }

    private static (string Provider, string ConnectionString) ReadConfiguration()
    {
        var provider = Environment.GetEnvironmentVariable(ProviderVariable);
        var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
        Skip.If(string.IsNullOrWhiteSpace(provider) && string.IsNullOrWhiteSpace(connectionString),
            "Set both database integration settings to use a disposable database.");
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return (provider, connectionString);
    }

    private static async Task WaitForDatabaseAsync(string provider, string connectionString)
    {
        using var services = CreateServices(provider, connectionString);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        while (!timeout.IsCancellationRequested)
        {
            await using var scope = services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<PayBridgeDbContext>();
            if (await context.Database.CanConnectAsync(timeout.Token))
            {
                return;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), timeout.Token);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                break;
            }
        }

        throw new InvalidOperationException($"The disposable {provider} database did not become ready.");
    }

    private static ServiceProvider CreateServices(string provider, string connectionString)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:PayBridgeDbContext"] = connectionString
            }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDBRepository(config, provider);
        services.AddPayBridge(config);
        return services.BuildServiceProvider();
    }

    private static string NewSqlServerDatabase(string connectionString) =>
        new SqlConnectionStringBuilder(connectionString)
        {
            InitialCatalog = $"paybridge_test_{Guid.NewGuid():N}"
        }.ConnectionString;

    private static PaymentTransaction NewPayment(DateTime createdAt, bool withKey = true) => new()
    {
        TransactionReference = $"payment-{Guid.NewGuid():N}",
        IdempotencyKey = withKey ? Guid.NewGuid().ToString("N") : null,
        CustomerEmail = "fixture@example.invalid",
        Amount = 100.01m,
        Currency = "GBP",
        Status = PaymentStatus.Pending,
        Gateway = PaymentGatewayType.Paystack,
        CreatedAt = createdAt
    };

    private static RefundTransaction NewRefund(PaymentTransaction payment, decimal amount) => new()
    {
        PaymentTransactionReference = payment.TransactionReference,
        IdempotencyKey = Guid.NewGuid().ToString("N"),
        Amount = amount,
        Currency = payment.Currency,
        Gateway = payment.Gateway
    };

    private static Task<RefundTransaction> FinalizeAsync(
        IRefundRepository refunds, RefundTransaction refund, DateTime processedAt) =>
        refunds.FinalizeAsync(refund, new RefundResponse
        {
            Success = true,
            Status = PaymentStatus.Refunded,
            RefundReference = $"confirmed-{refund.Id}",
            RefundDate = processedAt
        });
}
