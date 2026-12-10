using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Tests;

public abstract class StoreSuite(EntitlementsDatabase db)
{
    private static readonly DateTimeOffset Now = TestData.T0.AddDays(1);

    [Fact]
    public async Task Read_upsert_read_in_one_context_returns_the_new_state()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        await store.UpsertStoreGrantAsync(TestData.Subscription());
        var before = await store.FindStoreGrantAsync(Store.AppStore, "1000000000000001");
        var activeBefore = await store.ListActiveGrantsAsync(TestData.Alice, Now);

        await store.UpsertStoreGrantAsync(TestData.Subscription() with { SubscriptionStatus = SubscriptionStatus.Refunded, ObservedAt = TestData.T0.AddMinutes(1) });
        await store.MarkSupersededAsync(Store.AppStore, "1000000000000001", "1000000000000002");

        var after = await store.FindStoreGrantAsync(Store.AppStore, "1000000000000001");
        Assert.Equal(SubscriptionStatus.Active, before!.SubscriptionStatus);
        Assert.Single(activeBefore.StoreGrants);
        Assert.Equal(SubscriptionStatus.Refunded, after!.SubscriptionStatus);
        Assert.Equal("1000000000000002", after.SupersededBy);
        Assert.Empty((await store.ListActiveGrantsAsync(TestData.Alice, Now)).StoreGrants);
        Assert.Equal(SubscriptionStatus.Refunded, Assert.Single(await store.ListStoreGrantsAsync(TestData.Alice, 0, 10)).SubscriptionStatus);
        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Manual_grant_read_revoke_read_in_one_context_returns_the_new_state()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        var grant = TestData.Manual();
        await store.AddManualGrantAsync(grant);
        Assert.Single((await store.ListActiveGrantsAsync(TestData.Alice, Now)).ManualGrants);

        Assert.True(await store.RevokeManualGrantAsync(grant.Id, TestData.T0.AddHours(1), "admin-0001", null));

        Assert.Empty((await store.ListActiveGrantsAsync(TestData.Alice, Now)).ManualGrants);
        Assert.NotNull(Assert.Single(await store.ListManualGrantsAsync(TestData.Alice, 0, 10)).RevokedAt);
    }

    [Fact]
    public async Task Parallel_first_inserts_of_one_key_store_one_row_without_an_error()
    {
        var database = await db.CreateDatabaseAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(async () =>
        {
            await using var context = database.CreateContext();
            return await db.CreateStore(context).UpsertStoreGrantAsync(TestData.Subscription());
        })));

        Assert.Equal(1, results.Count(r => r == StoreGrantWriteResult.Inserted));
        Assert.Equal(49, results.Count(r => r == StoreGrantWriteResult.Stale));
        await using var check = database.CreateContext();
        Assert.Equal(1, await EntitlementsDatabase.CountAsync(check, "sb_store_grants"));
    }

    [Fact]
    public async Task A_duplicate_manual_grant_is_rejected_and_the_host_transaction_goes_on()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        var grant = TestData.Manual();
        await store.AddManualGrantAsync(grant);
        await using var transaction = await context.Database.BeginTransactionAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => store.AddManualGrantAsync(grant with { Reason = "second" }));
        await store.AddManualGrantAsync(TestData.Manual());
        await transaction.CommitAsync();

        Assert.Equal(2, (await store.ListManualGrantsAsync(TestData.Alice, 0, 10)).Count);
    }

    [Fact]
    public async Task Writes_inside_the_host_transaction_roll_back_with_it()
    {
        var database = await db.CreateDatabaseAsync();
        await using (var setup = database.CreateContext())
        {
            var setupStore = db.CreateStore(setup);
            await setupStore.UpsertStoreGrantAsync(TestData.Subscription("s-old"));
            await setupStore.AddManualGrantAsync(TestData.Manual() with { Id = Guid.Parse("00000000-0000-4000-8000-000000000001") });
        }

        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await store.UpsertStoreGrantAsync(TestData.Subscription("s-new"));
            await store.UpsertStoreGrantAsync(TestData.Subscription("s-old") with { ObservedAt = TestData.T0.AddDays(1), SubscriptionStatus = SubscriptionStatus.Expired });
            await store.MarkSupersededAsync(Store.AppStore, "s-old", "s-new");
            await store.AddManualGrantAsync(TestData.Manual());
            await store.RevokeManualGrantAsync(Guid.Parse("00000000-0000-4000-8000-000000000001"), TestData.T0, "admin-0001", null);
            await store.DeleteSubjectAsync(TestData.Bob);
            Assert.NotNull(await store.FindStoreGrantAsync(Store.AppStore, "s-new"));
            await transaction.RollbackAsync();
        }

        await using var check = database.CreateContext();
        var checkStore = db.CreateStore(check);
        Assert.Null(await checkStore.FindStoreGrantAsync(Store.AppStore, "s-new"));
        var old = await checkStore.FindStoreGrantAsync(Store.AppStore, "s-old");
        Assert.Equal(SubscriptionStatus.Active, old!.SubscriptionStatus);
        Assert.Null(old.SupersededBy);
        Assert.Null(Assert.Single(await checkStore.ListManualGrantsAsync(TestData.Alice, 0, 10)).RevokedAt);
    }

    [Fact]
    public async Task The_store_does_not_save_the_host_tracked_changes()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        context.Notes.Add(new Note { Text = "not saved yet" });

        await store.UpsertStoreGrantAsync(TestData.Subscription());
        await store.AddManualGrantAsync(TestData.Manual());
        await store.MarkSupersededAsync(Store.AppStore, "1000000000000001", "1000000000000002");
        await store.DeleteSubjectAsync(TestData.Bob);

        await using (var check = database.CreateContext())
        {
            Assert.Equal(0, await check.Notes.CountAsync());
        }

        Assert.Equal(EntityState.Added, Assert.Single(context.ChangeTracker.Entries()).State);
        await context.SaveChangesAsync();
        await using var after = database.CreateContext();
        Assert.Equal(1, await after.Notes.CountAsync());
    }

    [Fact]
    public async Task A_grant_and_the_host_data_commit_in_one_host_transaction()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        await using var transaction = await context.Database.BeginTransactionAsync();

        context.Notes.Add(new Note { Text = "audit entry" });
        await context.SaveChangesAsync();
        await store.AddManualGrantAsync(TestData.Manual());
        await transaction.CommitAsync();

        await using var check = database.CreateContext();
        Assert.Equal(1, await check.Notes.CountAsync());
        Assert.Single(await db.CreateStore(check).ListManualGrantsAsync(TestData.Alice, 0, 10));
    }

    [Fact]
    public async Task Times_with_an_offset_are_stored_as_utc()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        var plus3 = TimeSpan.FromHours(3);
        var grant = TestData.Subscription() with
        {
            Items = [new LineItem { ProductId = "premium_monthly", ExpiresAt = TestData.T0.AddDays(30).ToOffset(plus3) }],
            ExpiresAt = TestData.T0.AddDays(30).ToOffset(plus3),
            GracePeriodEndsAt = TestData.T0.AddDays(33).ToOffset(plus3),
            ObservedAt = TestData.T0.ToOffset(plus3),
            UpdatedAt = TestData.T0.ToOffset(plus3),
        };
        var manual = TestData.Manual() with { StartsAt = TestData.T0.ToOffset(plus3), EndsAt = TestData.T0.AddDays(7).ToOffset(plus3), GrantedAt = TestData.T0.ToOffset(plus3) };

        await store.UpsertStoreGrantAsync(grant);
        await store.AddManualGrantAsync(manual);
        Assert.True(await store.RevokeManualGrantAsync(manual.Id, TestData.T0.AddDays(8).ToOffset(-plus3), "admin-0001", null));
        var newer = await store.UpsertStoreGrantAsync(grant with { ObservedAt = TestData.T0.AddHours(2).ToOffset(plus3) });

        var found = (await store.FindStoreGrantAsync(Store.AppStore, grant.StoreKey))!;
        var stored = Assert.Single(await store.ListManualGrantsAsync(TestData.Alice, 0, 10));
        var active = await store.ListActiveGrantsAsync(TestData.Alice, TestData.T0.AddDays(29).ToOffset(TimeSpan.FromHours(-10)));
        Assert.Equal(StoreGrantWriteResult.Updated, newer);
        Assert.All(
            new DateTimeOffset?[] { found.ExpiresAt, found.GracePeriodEndsAt, found.ObservedAt, found.UpdatedAt, found.Items[0].ExpiresAt, stored.StartsAt, stored.EndsAt, stored.GrantedAt, stored.RevokedAt },
            t => Assert.Equal(TimeSpan.Zero, t!.Value.Offset));
        Assert.Equal(TestData.T0.AddHours(2), found.ObservedAt);
        Assert.Equal(TestData.T0.AddDays(30), found.ExpiresAt);
        Assert.Equal(TestData.T0.AddDays(8), stored.RevokedAt);
        Assert.Single(active.StoreGrants);
        Assert.Empty(active.ManualGrants);
    }

    [Fact]
    public async Task Line_items_keep_every_field()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        LineItem[] items =
        [
            new() { ProductId = "premium", Quantity = 3, PurchaseOptionId = "buy", OfferId = "intro", PlanId = "monthly", ExpiresAt = TestData.T0.AddDays(30) },
            new() { ProductId = "addon \"quoted\" 'x' {0} ünïcode" },
        ];

        await store.UpsertStoreGrantAsync(TestData.Subscription() with { Items = items });

        Assert.Equal(items, (await store.FindStoreGrantAsync(Store.AppStore, "1000000000000001"))!.Items);
    }

    [Fact]
    public async Task The_default_schema_and_no_prefix_work()
    {
        var database = await db.CreateDatabaseAsync<DefaultSchemaDbContext>(o => new DefaultSchemaDbContext(o));
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);

        Assert.Equal(StoreGrantWriteResult.Inserted, await store.UpsertStoreGrantAsync(TestData.Subscription()));
        await store.AddManualGrantAsync(TestData.Manual());

        Assert.Equal(1, await EntitlementsDatabase.CountAsync(context, "store_grants", schema: null));
        Assert.Single((await store.ListActiveGrantsAsync(TestData.Alice, Now)).ManualGrants);
    }

    [Fact]
    public async Task Tables_built_by_the_host_migration_pipeline_work()
    {
        // The operations that "dotnet ef migrations add" generates for an empty model history, run
        // through the migration SQL generator and executor instead of EnsureCreated.
        var database = await db.CreateDatabaseAsync<TestDbContext>(o => new TestDbContext(o), createTables: false);
        await using var context = database.CreateContext();
        var model = context.GetService<IDesignTimeModel>().Model;
        var operations = context.GetService<IMigrationsModelDiffer>().GetDifferences(null, model.GetRelationalModel());
        var commands = context.GetService<IMigrationsSqlGenerator>().Generate(operations, model);
        await context.GetService<IMigrationCommandExecutor>().ExecuteNonQueryAsync(commands, context.GetService<IRelationalConnection>());

        Assert.Contains(operations, o => o is CreateIndexOperation { Filter: "\"superseded_by\" IS NULL" });
        var store = db.CreateStore(context);
        Assert.Equal(StoreGrantWriteResult.Inserted, await store.UpsertStoreGrantAsync(TestData.Subscription()));
        Assert.Equal(StoreGrantWriteResult.Stale, await store.UpsertStoreGrantAsync(TestData.Subscription()));
        await store.AddManualGrantAsync(TestData.Manual());
        var active = await store.ListActiveGrantsAsync(TestData.Alice, Now);
        Assert.Single(active.StoreGrants);
        Assert.Single(active.ManualGrants);
        Assert.Equal("v1", (await db.CreateCatalogStore(context, TestData.Catalog("v1")).GetCatalogAsync()).Version);
    }

    [Fact]
    public async Task Another_provider_is_rejected()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>().UseInMemoryDatabase("other-provider").Options;
        await using var context = new TestDbContext(options);

        var store = Assert.Throws<StoreConfigurationException>(() => db.CreateStore(context));
        var catalog = Assert.Throws<StoreConfigurationException>(() => db.CreateCatalogStore(context));

        Assert.Contains(db.DisplayName, store.Message, StringComparison.Ordinal);
        Assert.Contains(db.DisplayName, catalog.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_context_without_the_model_is_rejected()
    {
        await using var context = new NoModelDbContext(db.OptionsWithoutDatabase<NoModelDbContext>());

        var error = Assert.Throws<StoreConfigurationException>(() => db.CreateStore(context));

        Assert.Contains(db.ModelMethodName, error.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => db.CreateStore(null!));
    }

    [Fact]
    public async Task A_model_of_another_database_is_rejected()
    {
        await using var context = new OtherDialectDbContext(db.OptionsWithoutDatabase<OtherDialectDbContext>());

        var store = Assert.Throws<StoreConfigurationException>(() => db.CreateStore(context));
        var catalog = Assert.Throws<StoreConfigurationException>(() => db.CreateCatalogStore(context));

        Assert.Contains(db.ModelMethodName, store.Message, StringComparison.Ordinal);
        Assert.Contains($"not for {db.DisplayName}", catalog.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Times_below_one_microsecond_are_cut_on_every_database()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);

        Assert.Equal(StoreGrantWriteResult.Inserted, await store.UpsertStoreGrantAsync(TestData.Subscription() with { ObservedAt = TestData.T0.AddTicks(5) }));
        var same = await store.UpsertStoreGrantAsync(TestData.Subscription() with { ObservedAt = TestData.T0.AddTicks(9), SubscriptionStatus = SubscriptionStatus.Expired });
        var newer = await store.UpsertStoreGrantAsync(TestData.Subscription() with { ObservedAt = TestData.T0.AddTicks(10), SubscriptionStatus = SubscriptionStatus.Expired });

        Assert.Equal(StoreGrantWriteResult.Stale, same);
        Assert.Equal(StoreGrantWriteResult.Updated, newer);
        Assert.Equal(TestData.T0.AddTicks(10), (await store.FindStoreGrantAsync(Store.AppStore, "1000000000000001"))!.ObservedAt);
    }

    [Fact]
    public async Task Keys_are_case_sensitive_and_ordered_ordinal()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        var upper = new EntitlementSubject("user", "Alice");
        var lower = new EntitlementSubject("user", "alice");

        Assert.Equal(StoreGrantWriteResult.Inserted, await store.UpsertStoreGrantAsync(TestData.Subscription("key-a") with { Subject = upper }));
        Assert.Equal(StoreGrantWriteResult.Inserted, await store.UpsertStoreGrantAsync(TestData.Subscription("KEY-A") with { Subject = upper }));
        Assert.Equal(StoreGrantWriteResult.Inserted, await store.UpsertStoreGrantAsync(TestData.Subscription("Key-B") with { Subject = lower }));
        await store.AddManualGrantAsync(TestData.Manual() with { Subject = lower });

        Assert.Equal(["KEY-A", "key-a"], (await store.ListStoreGrantsAsync(upper, 0, 10)).Select(g => g.StoreKey));
        Assert.Equal("Key-B", Assert.Single(await store.ListStoreGrantsAsync(lower, 0, 10)).StoreKey);
        Assert.Null(await store.FindStoreGrantAsync(Store.AppStore, "key-b"));
        Assert.Empty(await store.ListManualGrantsAsync(upper, 0, 10));
        Assert.Single(await store.ListManualGrantsAsync(lower, 0, 10));
        await store.DeleteSubjectAsync(upper);
        Assert.Single(await store.ListStoreGrantsAsync(lower, 0, 10));
    }

    [Fact]
    public async Task Line_item_values_are_compared_and_grouped_case_sensitive()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        await store.UpsertStoreGrantAsync(TestData.Subscription("k1") with { Items = [new LineItem { ProductId = "premium" }] });
        await store.UpsertStoreGrantAsync(TestData.Subscription("k2") with { Subject = TestData.Bob, Items = [new LineItem { ProductId = "Premium" }] });

        var products = await store.ListObservedProductsAsync(10);
        var lowerCount = await store.CountStoreGrantSubjectsAsync([new ProductRef { Store = Store.AppStore, ProductId = "premium" }], Now);
        var noneCount = await store.CountStoreGrantSubjectsAsync([new ProductRef { Store = Store.AppStore, ProductId = "PREMIUM" }], Now);

        Assert.Equal(["Premium", "premium"], products.Select(p => p.Product.ProductId).Order(StringComparer.Ordinal));
        Assert.Equal(1, lowerCount);
        Assert.Equal(0, noneCount);
    }

    [Fact]
    public async Task Keys_that_end_with_a_space_are_rejected()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        var spaced = new EntitlementSubject("user", "alice ");

        await Assert.ThrowsAsync<ArgumentException>(() => store.UpsertStoreGrantAsync(TestData.Subscription("key ")));
        await Assert.ThrowsAsync<ArgumentException>(() => store.UpsertStoreGrantAsync(TestData.Subscription() with { Subject = spaced }));
        await Assert.ThrowsAsync<ArgumentException>(() => store.AddManualGrantAsync(TestData.Manual() with { Subject = new EntitlementSubject("user ", "alice") }));
        await Assert.ThrowsAsync<ArgumentException>(() => store.FindStoreGrantAsync(Store.AppStore, "key "));
        await Assert.ThrowsAsync<ArgumentException>(() => store.MarkSupersededAsync(Store.AppStore, "a", "b "));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ListActiveGrantsAsync(spaced, Now));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ListStoreGrantsAsync(spaced, 0, 10));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ListManualGrantsAsync(spaced, 0, 10));
        await Assert.ThrowsAsync<ArgumentException>(() => store.FindManualGrantAsync(spaced, Guid.NewGuid()));
        await Assert.ThrowsAsync<ArgumentException>(() => store.DeleteSubjectAsync(spaced));
        Assert.Equal(StoreGrantWriteResult.Inserted, await store.UpsertStoreGrantAsync(TestData.Subscription(" key") with { Subject = new EntitlementSubject("user", " alice") }));
    }

    [Fact]
    public async Task Parallel_upserts_and_subject_deletions_never_fail()
    {
        var database = await db.CreateDatabaseAsync();

        var work = Enumerable.Range(0, 40).Select(i => Task.Run(async () =>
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
        }));
        await Task.WhenAll(work);

        await using var check = database.CreateContext();
        Assert.InRange(await EntitlementsDatabase.CountAsync(check, "sb_store_grants"), 0, 1);
    }

    [Fact]
    public async Task A_subject_deletion_removes_both_tables_and_rolls_back_with_the_host_transaction()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        await store.UpsertStoreGrantAsync(TestData.Subscription());
        await store.AddManualGrantAsync(TestData.Manual());

        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await store.DeleteSubjectAsync(TestData.Alice);
            Assert.Empty(await store.ListStoreGrantsAsync(TestData.Alice, 0, 10));
            await transaction.RollbackAsync();
        }

        Assert.Single(await store.ListStoreGrantsAsync(TestData.Alice, 0, 10));
        await store.DeleteSubjectAsync(TestData.Alice);
        Assert.Empty(await store.ListStoreGrantsAsync(TestData.Alice, 0, 10));
        Assert.Empty(await store.ListManualGrantsAsync(TestData.Alice, 0, 10));
    }

    [Fact]
    public async Task A_subject_deletion_without_a_host_transaction_changes_both_tables_or_none()
    {
        var database = await db.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = db.CreateStore(context);
        await store.UpsertStoreGrantAsync(TestData.Subscription());
        await store.AddManualGrantAsync(TestData.Manual());
        await db.BlockStoreGrantDeletesAsync(context);

        // The manual grants go first; the store grants fail. Nothing may stay deleted.
        await Assert.ThrowsAnyAsync<Exception>(() => store.DeleteSubjectAsync(TestData.Alice));

        Assert.Null(context.Database.CurrentTransaction);
        Assert.Single(await store.ListManualGrantsAsync(TestData.Alice, 0, 10));
        Assert.Single(await store.ListStoreGrantsAsync(TestData.Alice, 0, 10));
        await using var check = database.CreateContext();
        Assert.Equal(1, await EntitlementsDatabase.CountAsync(check, "sb_manual_grants"));
    }
}
