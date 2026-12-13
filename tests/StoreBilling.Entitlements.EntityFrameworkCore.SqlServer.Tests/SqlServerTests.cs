using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.EntityFrameworkCore.SqlServer.Tests;

[Collection(SqlServerTests.Name)]
public class SqlServerModelAndBatchTests(SqlServerFixture db)
{
    private static readonly DateTimeOffset Now = TestData.T0.AddDays(1);

    [Fact]
    public void Text_is_binary_collated_keys_have_limits_and_times_are_datetimeoffset_6()
    {
        using var context = new TestDbContext(db.OptionsWithoutDatabase<TestDbContext>());
        var model = context.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var grants = model.Tables.Single(t => t.Name == "sb_store_grants");
        var manual = model.Tables.Single(t => t.Name == "sb_manual_grants");

        Assert.Equal("nvarchar(32)", grants.FindColumn("store")!.StoreType);
        Assert.Equal("nvarchar(800)", grants.FindColumn("store_key")!.StoreType);
        Assert.Equal("nvarchar(64)", grants.FindColumn("subject_type")!.StoreType);
        Assert.Equal("nvarchar(768)", grants.FindColumn("subject_id")!.StoreType);
        Assert.Equal("nvarchar(max)", grants.FindColumn("items")!.StoreType);
        Assert.Equal("datetimeoffset(6)", grants.FindColumn("observed_at")!.StoreType);
        Assert.Equal("datetimeoffset(6)", manual.FindColumn("granted_at")!.StoreType);
        var chains = model.Tables.Single(t => t.Name == "sb_subscription_chains");
        var events = model.Tables.Single(t => t.Name == "sb_subscription_events");
        Assert.Equal("nvarchar(800)", chains.FindColumn("chain_id")!.StoreType);
        Assert.Equal("nvarchar(32)", events.FindColumn("type")!.StoreType);
        Assert.Equal("datetimeoffset(6)", events.FindColumn("occurred_at")!.StoreType);
        Assert.All(
            grants.Columns.Concat(manual.Columns).Concat(chains.Columns).Concat(events.Columns).Where(c => c.StoreType.StartsWith("nvarchar(", StringComparison.Ordinal) && c.Name != "items"),
            c => Assert.Equal("Latin1_General_100_BIN2", c.Collation));

        // The nonclustered index key limit of SQL Server is 1700 bytes (2 bytes for each nvarchar character).
        Assert.All(
            model.Tables.SelectMany(t => t.Indexes),
            i => Assert.InRange(i.Columns.Sum(c => c.StoreType.StartsWith("nvarchar(", StringComparison.Ordinal) ? 2 * c.MaxLength!.Value : 10), 0, 1700));
    }

    [Fact]
    public async Task Keys_with_the_maximum_length_are_stored_and_longer_keys_are_rejected_before_sql()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        var longest = new EntitlementSubject(new string('t', 64), new string('s', 768));
        var key = new string('k', 800);

        Assert.Equal(StoreGrantWriteResult.Inserted, await store.UpsertStoreGrantAsync(TestData.Subscription(key) with { Subject = longest }));
        await store.AddManualGrantAsync(TestData.Manual() with { Subject = longest });
        Assert.Equal(key, (await store.FindStoreGrantAsync(Store.AppStore, key))!.StoreKey);

        await Assert.ThrowsAsync<ArgumentException>(() => store.UpsertStoreGrantAsync(TestData.Subscription(key + "k")));
        await Assert.ThrowsAsync<ArgumentException>(() => store.UpsertStoreGrantAsync(TestData.Subscription() with { Subject = new EntitlementSubject(new string('t', 65), "a") }));
        await Assert.ThrowsAsync<ArgumentException>(() => store.AddManualGrantAsync(TestData.Manual() with { Subject = new EntitlementSubject("user", new string('s', 769)) }));
        Assert.Equal(1, await EntitlementsDatabase.CountAsync(context, "sb_store_grants"));
    }

    [Fact]
    public async Task Without_read_committed_snapshot_parallel_first_inserts_store_one_row()
    {
        var database = await db.CreateDatabaseAsync<TestDbContext>(o => new TestDbContext(o), createTables: true, readCommittedSnapshot: false);

        var results = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => Task.Run(async () =>
        {
            await using var context = database.CreateContext();
            return await db.CreateStore(context).UpsertStoreGrantAsync(TestData.Subscription());
        })));

        Assert.Equal(1, results.Count(r => r == StoreGrantWriteResult.Inserted));
        Assert.Equal(29, results.Count(r => r == StoreGrantWriteResult.Stale));
    }

    [Fact]
    public async Task Writes_and_deletions_work_with_a_retry_execution_strategy()
    {
        var database = await db.CreateDatabaseAsync<TestDbContext>(o => new TestDbContext(o), createTables: true, readCommittedSnapshot: true, o => o.EnableRetryOnFailure());
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);

        Assert.Equal(StoreGrantWriteResult.Inserted, await store.UpsertStoreGrantAsync(TestData.Subscription()));
        await store.AddManualGrantAsync(TestData.Manual());
        await store.DeleteSubjectAsync(TestData.Alice);

        Assert.Empty((await store.ListActiveGrantsAsync(TestData.Alice, Now)).StoreGrants);
        Assert.Empty(await store.ListManualGrantsAsync(TestData.Alice, 0, 10));
    }

    [Fact]
    public async Task A_caught_duplicate_keeps_the_host_transaction_usable_also_with_xact_abort_on()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        var grant = TestData.Manual();
        await store.AddManualGrantAsync(grant);
        await store.UpsertStoreGrantAsync(TestData.Subscription());
        await using var transaction = await context.Database.BeginTransactionAsync();
        await context.Database.ExecuteSqlRawAsync("SET XACT_ABORT ON");

        await Assert.ThrowsAsync<ArgumentException>(() => store.AddManualGrantAsync(grant));
        Assert.Equal(StoreGrantWriteResult.Stale, await store.UpsertStoreGrantAsync(TestData.Subscription()));
        Assert.Equal(StoreGrantWriteResult.Updated, await store.UpsertStoreGrantAsync(TestData.Subscription() with { ObservedAt = TestData.T0.AddMinutes(1) }));
        await store.AddManualGrantAsync(TestData.Manual());
        await transaction.CommitAsync();

        Assert.Equal(2, (await store.ListManualGrantsAsync(TestData.Alice, 0, 10)).Count);
    }

    [Fact]
    public async Task Trailing_spaces_would_match_on_sql_server_so_the_store_rejects_them()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        await db.CreateStore(context).UpsertStoreGrantAsync(TestData.Subscription("key"));

        // The database rule that the store guards against: SQL Server ignores trailing spaces in "=".
        var matches = (await context.Database.SqlQueryRaw<int>("SELECT CASE WHEN N'key' = N'key ' COLLATE Latin1_General_100_BIN2 THEN 1 ELSE 0 END AS [Value]").ToListAsync())[0];

        Assert.Equal(1, matches);
        await Assert.ThrowsAsync<ArgumentException>(() => db.CreateStore(context).FindStoreGrantAsync(Store.AppStore, "key "));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Parallel_upserts_and_subject_deletions_of_one_subject_do_not_deadlock(bool readCommittedSnapshot)
    {
        // An insert writes the subject index before the unique index. A deletion or update that sought the
        // subject index locked those entries in the other order (error 1205, seen on CI). The deadlock
        // counter of the server must not move, so also a deadlock that the retry hides fails the test.
        // READ_COMMITTED_SNAPSHOT ON is the Azure SQL Database default, OFF the SQL Server default.
        var deadlocksBefore = await DeadlockCountAsync();

        for (var round = 0; round < 30; round++)
        {
            var database = await db.CreateDatabaseAsync<TestDbContext>(o => new TestDbContext(o), createTables: true, readCommittedSnapshot);
            await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(async () =>
            {
                await using var context = database.CreateContext();
                var store = db.CreateStore(context);
                if (i % 4 == 3)
                {
                    await store.DeleteSubjectAsync(TestData.Alice);
                }
                else
                {
                    await store.UpsertStoreGrantAsync(TestData.Subscription() with { ObservedAt = TestData.T0.AddSeconds(i) });
                }
            })));
        }

        Assert.Equal(deadlocksBefore, await DeadlockCountAsync());
    }

    private async Task<long> DeadlockCountAsync()
    {
        var database = await db.CreateDatabaseAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT cntr_value FROM sys.dm_os_performance_counters WHERE counter_name LIKE 'Number of Deadlocks/sec%' AND instance_name = '_Total'";
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
