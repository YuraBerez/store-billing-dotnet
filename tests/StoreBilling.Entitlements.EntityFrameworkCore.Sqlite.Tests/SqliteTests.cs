using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Sqlite.Tests;

[Collection(SqliteTests.Name)]
public class SqliteModelAndLockTests(SqliteFixture db)
{
    [Fact]
    public async Task The_transaction_of_the_store_holds_the_write_lock_from_its_start()
    {
        // The store's own transaction (Database.BeginTransaction, as in a host transaction) is BEGIN
        // IMMEDIATE: a second writer cannot start until it ends, so the history diff and its write see
        // the same rows. A deferred transaction would only take the lock at its first write.
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        await using var transaction = await context.Database.BeginTransactionAsync();

        var other = new SqliteConnectionStringBuilder(database.ConnectionString) { DefaultTimeout = 1 }.ConnectionString;
        await using var connection = new SqliteConnection(other);
        await connection.OpenAsync();
        await using var begin = connection.CreateCommand();
        begin.CommandText = "BEGIN IMMEDIATE";

        var busy = await Assert.ThrowsAsync<SqliteException>(() => begin.ExecuteNonQueryAsync());
        Assert.Equal(5, busy.SqliteErrorCode);
    }

    [Fact]
    public void Times_are_integer_columns_and_there_is_no_schema()
    {
        using var context = new TestDbContext(db.OptionsWithoutDatabase<TestDbContext>());
        var tables = context.Model.GetRelationalModel().Tables.ToDictionary(t => t.Name);

        Assert.Equal(["notes", "sb_catalog", "sb_manual_grants", "sb_store_grants", "sb_subscription_chains", "sb_subscription_events"], tables.Keys.Order(StringComparer.Ordinal));
        Assert.All(tables.Values, t => Assert.Null(t.Schema));
        var grants = tables["sb_store_grants"];
        string[] grantTimes = ["expires_at", "grace_period_ends_at", "started_at", "observed_at", "updated_at"];
        string[] manualTimes = ["starts_at", "ends_at", "granted_at", "revoked_at"];
        Assert.All(grantTimes, c => Assert.Equal("INTEGER", grants.FindColumn(c)!.StoreType));
        Assert.All(manualTimes, c => Assert.Equal("INTEGER", tables["sb_manual_grants"].FindColumn(c)!.StoreType));
        Assert.Equal("TEXT", grants.FindColumn("items")!.StoreType);
        Assert.All(["started_at", "auto_renew_off_at", "ended_at", "last_event_at"], c => Assert.Equal("INTEGER", tables["sb_subscription_chains"].FindColumn(c)!.StoreType));
        Assert.All(["occurred_at", "observed_at", "expires_at"], c => Assert.Equal("INTEGER", tables["sb_subscription_events"].FindColumn(c)!.StoreType));
        Assert.Throws<ArgumentNullException>(() => SqliteEntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlementsForSqlite(null!));
        Assert.Throws<ArgumentNullException>(() => new ModelBuilder().ApplyStoreBillingEntitlementsForSqlite(null!));
    }

    [Fact]
    public async Task Times_before_1970_and_far_in_the_future_compare_and_order_correctly()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        var old = new DateTimeOffset(1950, 6, 1, 12, 0, 0, TimeSpan.FromHours(2)).AddTicks(15);
        var far = new DateTimeOffset(9000, 1, 1, 0, 0, 0, TimeSpan.Zero);

        await store.UpsertStoreGrantAsync(TestData.Subscription("old") with { ObservedAt = old, ExpiresAt = far });
        await store.UpsertStoreGrantAsync(TestData.Subscription("new") with { ObservedAt = TestData.T0, ExpiresAt = old });

        var page = await store.ListStoreGrantsAsync(TestData.Alice, 0, 10);
        var active = await store.ListActiveGrantsAsync(TestData.Alice, TestData.T0);
        Assert.Equal(["new", "old"], page.Select(g => g.StoreKey));
        Assert.Equal(old.ToUniversalTime().AddTicks(-5), page[1].ObservedAt);
        Assert.Equal(far, page[1].ExpiresAt);
        Assert.Equal("old", Assert.Single(active.StoreGrants).StoreKey);
        Assert.Equal(TimeSpan.Zero, page[1].ObservedAt.Offset);
    }

    [Fact]
    public async Task A_second_host_transaction_waits_for_the_first_and_then_writes_correctly()
    {
        var database = await db.CreateDatabaseAsync();
        await using var first = database.CreateContext();
        await using var second = database.CreateContext();
        await using var firstTransaction = await first.Database.BeginTransactionAsync();
        Assert.Equal(StoreGrantWriteResult.Inserted, await db.CreateStore(first).UpsertStoreGrantAsync(TestData.Subscription()));

        // Microsoft.Data.Sqlite starts a transaction with BEGIN IMMEDIATE: the second one waits for the
        // write lock. Its async methods block the thread, so the wait runs on another thread.
        var secondTransaction = Task.Run(() => second.Database.BeginTransactionAsync());
        await Task.Delay(200);
        Assert.False(secondTransaction.IsCompleted);
        await firstTransaction.CommitAsync();
        await using var started = await secondTransaction;
        var raced = await db.CreateStore(second).UpsertStoreGrantAsync(TestData.Subscription() with { ObservedAt = TestData.T0.AddMinutes(1) });
        await started.CommitAsync();

        Assert.Equal(StoreGrantWriteResult.Updated, raced);
    }

    [Fact]
    public async Task A_writer_that_waits_longer_than_the_timeout_gets_sqlite_busy()
    {
        var database = await db.CreateDatabaseAsync();
        var shortTimeout = new SqliteConnectionStringBuilder(database.ConnectionString) { DefaultTimeout = 1 }.ConnectionString;
        await using var holder = database.CreateContext();
        await using var transaction = await holder.Database.BeginTransactionAsync();
        await db.CreateStore(holder).UpsertStoreGrantAsync(TestData.Subscription());
        await using var waiting = new TestDbContext(new DbContextOptionsBuilder<TestDbContext>().UseSqlite(shortTimeout).Options);

        var error = await Assert.ThrowsAsync<SqliteException>(() => db.CreateStore(waiting).AddManualGrantAsync(TestData.Manual()));

        Assert.Equal(5, error.SqliteErrorCode); // SQLITE_BUSY
    }
}
