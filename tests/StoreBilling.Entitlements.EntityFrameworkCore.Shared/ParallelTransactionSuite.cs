using StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Tests;

/// <summary>Tests for databases where two host transactions write at the same time (PostgreSQL, SQL Server; not SQLite).</summary>
public abstract class ParallelTransactionSuite(EntitlementsDatabase db)
{
    [Fact]
    public async Task An_insert_race_inside_a_host_transaction_does_not_abort_it()
    {
        var database = await db.CreateDatabaseAsync();
        await using var first = database.CreateContext();
        await using var second = database.CreateContext();
        await using var firstTransaction = await first.Database.BeginTransactionAsync();
        await using var secondTransaction = await second.Database.BeginTransactionAsync();
        var firstStore = db.CreateStore(first);
        var secondStore = db.CreateStore(second);

        Assert.Equal(StoreGrantWriteResult.Inserted, await firstStore.UpsertStoreGrantAsync(TestData.Subscription()));
        var racing = secondStore.UpsertStoreGrantAsync(TestData.Subscription() with { ObservedAt = TestData.T0.AddMinutes(1) });
        await Task.Delay(200);
        Assert.False(racing.IsCompleted);
        await firstTransaction.CommitAsync();
        var raced = await racing;
        var stale = await secondStore.UpsertStoreGrantAsync(TestData.Subscription());
        await secondStore.AddManualGrantAsync(TestData.Manual());
        await secondTransaction.CommitAsync();

        Assert.Equal(StoreGrantWriteResult.Updated, raced);
        Assert.Equal(StoreGrantWriteResult.Stale, stale);
        await using var check = database.CreateContext();
        var store = db.CreateStore(check);
        Assert.Equal(TestData.T0.AddMinutes(1), (await store.FindStoreGrantAsync(Store.AppStore, "1000000000000001"))!.ObservedAt);
        Assert.Single(await store.ListManualGrantsAsync(TestData.Alice, 0, 10));
    }

    [Fact]
    public async Task Host_transactions_that_write_different_new_grants_do_not_wait_for_each_other()
    {
        var database = await db.CreateDatabaseAsync();
        await using var first = database.CreateContext();
        await using var second = database.CreateContext();
        await using var firstTransaction = await first.Database.BeginTransactionAsync();
        await using var secondTransaction = await second.Database.BeginTransactionAsync();
        Assert.Equal(StoreGrantWriteResult.Inserted, await db.CreateStore(first).UpsertStoreGrantAsync(TestData.Subscription("k1")));
        await db.CreateStore(first).AddManualGrantAsync(TestData.Manual());

        // Only the written rows are locked (no key-range lock), so the second write does not wait for the first commit.
        var other = Task.Run(() => db.CreateStore(second).UpsertStoreGrantAsync(TestData.Subscription("k2") with { Subject = TestData.Bob }));
        var completed = await Task.WhenAny(other, Task.Delay(TimeSpan.FromSeconds(10)));
        await db.CreateStore(second).AddManualGrantAsync(TestData.Manual() with { Subject = TestData.Bob });
        await firstTransaction.CommitAsync();
        await secondTransaction.CommitAsync();

        Assert.Same(other, completed);
        Assert.Equal(StoreGrantWriteResult.Inserted, await other);
    }

    [Fact]
    public async Task Host_transactions_that_apply_different_new_chains_do_not_wait_for_each_other()
    {
        var database = await db.CreateDatabaseAsync();
        await using var first = database.CreateContext();
        await using var second = database.CreateContext();
        await using var firstTransaction = await first.Database.BeginTransactionAsync();
        await using var secondTransaction = await second.Database.BeginTransactionAsync();
        Assert.Equal(StoreGrantWriteResult.Inserted, await db.CreateStore(first).ApplyStoreGrantAsync(TestData.Subscription("k1") with { AutoRenews = true }));

        // The chain lock covers only the chain row of the grant.
        var other = Task.Run(() => db.CreateStore(second).ApplyStoreGrantAsync(TestData.Subscription("k2") with { Subject = TestData.Bob, AutoRenews = true }));
        var completed = await Task.WhenAny(other, Task.Delay(TimeSpan.FromSeconds(10)));
        await firstTransaction.CommitAsync();
        await secondTransaction.CommitAsync();

        Assert.Same(other, completed);
        Assert.Equal(StoreGrantWriteResult.Inserted, await other);
    }

    [Fact]
    public async Task A_snapshot_of_a_chain_waits_for_the_host_transaction_that_holds_the_chain()
    {
        var database = await db.CreateDatabaseAsync();
        await using (var setup = database.CreateContext())
        {
            await db.CreateStore(setup).ApplyStoreGrantAsync(TestData.Subscription() with { AutoRenews = true });
        }

        await using var first = database.CreateContext();
        await using var firstTransaction = await first.Database.BeginTransactionAsync();
        await db.CreateStore(first).ApplyStoreGrantAsync(TestData.Subscription() with { AutoRenews = false, ObservedAt = TestData.T0.AddMinutes(1) });
        var racing = Task.Run(async () =>
        {
            await using var second = database.CreateContext();
            return await db.CreateStore(second).ApplyStoreGrantAsync(TestData.Subscription() with { AutoRenews = false, ObservedAt = TestData.T0.AddMinutes(2) });
        });
        await Task.Delay(200);
        Assert.False(racing.IsCompleted);
        await firstTransaction.CommitAsync();

        Assert.Equal(StoreGrantWriteResult.Updated, await racing);
        await using var check = database.CreateContext();
        var events = await db.CreateStore(check).ListSubscriptionEventsAsync(Store.AppStore, "1000000000000001");
        Assert.Single(events, e => e.Type == SubscriptionEventType.AutoRenewDisabled);
    }
}
