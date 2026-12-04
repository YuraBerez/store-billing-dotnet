using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Tests;

[Collection(PostgresTests.Name)]
public class EntityFrameworkEntitlementCatalogStoreTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Without_a_row_and_a_seed_the_catalog_is_empty_and_a_save_inserts_it()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = new EntityFrameworkEntitlementCatalogStore(context);

        Assert.Same(EntitlementCatalog.Empty, await store.GetCatalogAsync());
        Assert.False(await store.SaveCatalogAsync(TestData.Catalog(), "v1"));
        Assert.True(await store.SaveCatalogAsync(TestData.Catalog(), EntitlementCatalog.Empty.Version));
        Assert.False(await store.SaveCatalogAsync(TestData.Catalog(), EntitlementCatalog.Empty.Version));

        var saved = await store.GetCatalogAsync();
        Assert.Equal(3, saved.Features.Count);
        Assert.NotEqual(EntitlementCatalog.Empty.Version, saved.Version);
    }

    [Fact]
    public async Task The_seed_is_written_once_and_never_over_a_stored_catalog()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        Assert.Equal("v1", (await new EntityFrameworkEntitlementCatalogStore(context, TestData.Catalog("v1")).GetCatalogAsync()).Version);

        var other = await new EntityFrameworkEntitlementCatalogStore(context, EntitlementCatalog.Create([new FeatureDefinition("other")], [], [], "v2")).GetCatalogAsync();

        Assert.Equal("v1", other.Version);
        Assert.Equal(3, other.Features.Count);
    }

    [Fact]
    public async Task Parallel_seeds_store_one_catalog()
    {
        var database = await postgres.CreateDatabaseAsync();

        var versions = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(async () =>
        {
            await using var context = database.CreateContext();
            var seed = EntitlementCatalog.Create([new FeatureDefinition($"f-{i:D2}")], [], [], $"seed-{i:D2}");
            return (await new EntityFrameworkEntitlementCatalogStore(context, seed).GetCatalogAsync()).Version;
        })));

        Assert.Single(versions.Distinct());
        await using var check = database.CreateContext();
        Assert.Equal(1L, (await check.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM \"billing\".\"sb_catalog\"").ToListAsync())[0]);
    }

    [Fact]
    public async Task A_stored_catalog_that_differs_from_the_seed_logs_a_warning_once()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        await new EntityFrameworkEntitlementCatalogStore(context, TestData.Catalog()).GetCatalogAsync();
        var logs = new ListLoggerFactory();
        var seed = EntitlementCatalog.Create([new FeatureDefinition("other")], [], []);

        await new EntityFrameworkEntitlementCatalogStore(context, seed, logger: logs.CreateLogger("catalog")).GetCatalogAsync();
        await new EntityFrameworkEntitlementCatalogStore(context, seed, logger: logs.CreateLogger("catalog")).GetCatalogAsync();

        var warning = Assert.Single(logs.Entries, e => e.EventId.Id == 6011);
        Assert.Equal(LogLevel.Warning, warning.Level);
    }

    [Fact]
    public async Task A_stored_catalog_equal_to_the_seed_in_another_order_logs_nothing()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var stored = TestData.Catalog();
        await new EntityFrameworkEntitlementCatalogStore(context, stored).GetCatalogAsync();
        var logs = new ListLoggerFactory();
        var reordered = EntitlementCatalog.Create(stored.Features.Reverse(), stored.Entitlements.Reverse(), stored.Products.Reverse());

        await new EntityFrameworkEntitlementCatalogStore(context, reordered, logger: logs.CreateLogger("catalog")).GetCatalogAsync();
        await new EntityFrameworkEntitlementCatalogStore(context, EntitlementCatalog.Empty, logger: logs.CreateLogger("catalog")).GetCatalogAsync();

        Assert.DoesNotContain(logs.Entries, e => e.EventId.Id == 6011);
    }

    [Fact]
    public async Task Null_arguments_are_rejected()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        var store = new EntityFrameworkEntitlementCatalogStore(context);

        Assert.Throws<ArgumentNullException>(() => new EntityFrameworkEntitlementCatalogStore(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.SaveCatalogAsync(null!, "v1"));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.SaveCatalogAsync(EntitlementCatalog.Empty, null!));
    }
}
