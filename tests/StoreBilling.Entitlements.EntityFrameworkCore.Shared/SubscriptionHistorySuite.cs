using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Tests;

/// <summary>The transaction of the event history writes on each database.</summary>
public abstract class SubscriptionHistorySuite(EntitlementsDatabase db)
{
    [Fact]
    public async Task A_host_rollback_removes_the_grant_its_events_and_its_chain()
    {
        var database = await db.CreateDatabaseAsync();
        await using (var context = database.CreateContext())
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            var result = await db.CreateStore(context).ApplyStoreGrantAsync(TestData.Subscription() with { AutoRenews = true });
            Assert.Equal(StoreGrantWriteResult.Inserted, result);
            await transaction.RollbackAsync();
        }

        await using var check = database.CreateContext();
        Assert.Equal(0, await EntitlementsDatabase.CountAsync(check, "sb_store_grants", Schema));
        Assert.Equal(0, await EntitlementsDatabase.CountAsync(check, "sb_subscription_chains", Schema));
        Assert.Equal(0, await EntitlementsDatabase.CountAsync(check, "sb_subscription_events", Schema));
    }

    [Fact]
    public async Task A_host_commit_keeps_the_grant_its_events_and_its_chain()
    {
        var database = await db.CreateDatabaseAsync();
        await using (var context = database.CreateContext())
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            await db.CreateStore(context).ApplyStoreGrantAsync(TestData.Subscription() with { AutoRenews = true });
            await transaction.CommitAsync();
        }

        await using var check = database.CreateContext();
        Assert.Equal(1, await EntitlementsDatabase.CountAsync(check, "sb_subscription_chains", Schema));
        Assert.Equal(1, await EntitlementsDatabase.CountAsync(check, "sb_subscription_events", Schema));
    }

    [Fact]
    public async Task Without_a_host_transaction_the_store_opens_one_for_a_subscription_and_none_for_a_purchase()
    {
        var database = await db.CreateDatabaseAsync();
        var transactions = new TransactionLog();
        await using var context = new TestDbContext(new DbContextOptionsBuilder<TestDbContext>(database.Options).AddInterceptors(transactions).Options);
        var store = db.CreateStore(context);

        await store.ApplyStoreGrantAsync(TestData.Subscription() with { AutoRenews = true });
        Assert.Equal(1, transactions.Started);
        await store.ApplyStoreGrantAsync(TestData.Purchase());
        Assert.Equal(1, transactions.Started);

        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await store.ApplyStoreGrantAsync(TestData.Subscription("1000000000000002") with { AutoRenews = true });
            await transaction.CommitAsync();
        }

        // Only the host's own transaction: the store joined it.
        Assert.Equal(2, transactions.Started);
        Assert.Equal(2, await EntitlementsDatabase.CountAsync(context, "sb_subscription_chains", Schema));
    }

    [Fact]
    public async Task A_stale_first_write_leaves_no_empty_chain_row()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);

        // A grant stored before the history, by the plain upsert: a stale apply must not leave a chain row behind.
        // The deprecated Upsert writes a grant with no chain: a legacy fixture (ADR-0012).
#pragma warning disable CS0618
        await store.UpsertStoreGrantAsync(TestData.Subscription() with { ObservedAt = TestData.T0.AddMinutes(5) });
#pragma warning restore CS0618
        Assert.Equal(StoreGrantWriteResult.Stale, await store.ApplyStoreGrantAsync(TestData.Subscription()));

        Assert.Equal(0, await EntitlementsDatabase.CountAsync(context, "sb_subscription_chains", Schema));
    }

    private static string? Schema => TestProvider.SupportsSchemas ? "billing" : null;

    private sealed class TransactionLog : DbTransactionInterceptor
    {
        public int Started { get; private set; }

        public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            Started++;
            return ValueTask.FromResult(result);
        }
    }
}
