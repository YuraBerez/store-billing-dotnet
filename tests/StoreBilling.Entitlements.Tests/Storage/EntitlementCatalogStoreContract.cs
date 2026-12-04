using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Storage;

/// <summary>The behavior every <see cref="IEntitlementCatalogStore"/> must have.</summary>
public abstract class EntitlementCatalogStoreContract
{
    /// <summary>Creates a store that holds <paramref name="initial"/>.</summary>
    protected abstract Task<IEntitlementCatalogStore> CreateStoreAsync(EntitlementCatalog initial);

    /// <summary>A catalog that uses every field: display names, plans, offers, a price-like plan ID and empty mappings.</summary>
    private static EntitlementCatalog FullCatalog(string? version = "v1") => EntitlementCatalog.Create(
        [
            new FeatureDefinition("offline_maps") { DisplayName = "Offline maps" },
            new FeatureDefinition("no_ads"),
            new FeatureDefinition("export") { DisplayName = "Export" },
        ],
        [
            new EntitlementDefinition("premium") { DisplayName = "Premium", FeatureKeys = ["offline_maps", "no_ads"] },
            new EntitlementDefinition("pro") { FeatureKeys = ["export"] },
            new EntitlementDefinition("empty.v2-x") { DisplayName = "No features" },
        ],
        [
            new ProductMapping(new ProductRef { Store = Store.AppStore, ProductId = "premium_monthly", OfferId = "intro_offer" }) { DisplayName = "Monthly", EntitlementKeys = ["premium"] },
            new ProductMapping(new ProductRef { Store = Store.GooglePlay, ProductId = "premium" }) { EntitlementKeys = ["premium"] },
            new ProductMapping(new ProductRef { Store = Store.GooglePlay, ProductId = "premium", PlanId = "yearly" }) { EntitlementKeys = ["pro", "premium"] },
            new ProductMapping(new ProductRef { Store = Store.GooglePlay, ProductId = "prod_123", PlanId = "price_456", OfferId = "offer-1" }) { DisplayName = "Price", EntitlementKeys = ["pro"] },
            new ProductMapping(new ProductRef { Store = Store.GooglePlay, ProductId = "trial_only" }),
        ],
        version);

    [Fact]
    public async Task Returns_the_stored_catalog_with_every_field()
    {
        var initial = FullCatalog("v1");
        var store = await CreateStoreAsync(initial);

        var catalog = await store.GetCatalogAsync();

        Assert.Equal("v1", catalog.Version);
        AssertSameDefinitions(initial, catalog);
    }

    [Fact]
    public async Task Save_with_the_stored_version_replaces_the_catalog_and_changes_the_version()
    {
        var store = await CreateStoreAsync(TestData.Catalog("v1"));
        var edited = FullCatalog("v1");

        var saved = await store.SaveCatalogAsync(edited, "v1");

        Assert.True(saved);
        var catalog = await store.GetCatalogAsync();
        Assert.NotEqual("v1", catalog.Version);
        AssertSameDefinitions(edited, catalog);
    }

    [Fact]
    public async Task A_plan_mapping_still_matches_only_its_plan_after_a_save()
    {
        var store = await CreateStoreAsync(EntitlementCatalog.Empty);
        Assert.True(await store.SaveCatalogAsync(FullCatalog(), EntitlementCatalog.Empty.Version));

        var catalog = await store.GetCatalogAsync();

        Assert.Equal(["premium"], catalog.ResolveEntitlements(Store.GooglePlay, new LineItem { ProductId = "premium", PlanId = "monthly" }));
        Assert.Equal(["premium", "pro"], catalog.ResolveEntitlements(Store.GooglePlay, new LineItem { ProductId = "premium", PlanId = "yearly" }).Order(StringComparer.Ordinal));
        Assert.Empty(catalog.ResolveEntitlements(Store.GooglePlay, new LineItem { ProductId = "prod_123", PlanId = "price_789", OfferId = "offer-1" }));
        Assert.Empty(catalog.ResolveEntitlements(Store.GooglePlay, new LineItem { ProductId = "prod_123", PlanId = "price_456" }));
        Assert.Equal(["pro"], catalog.ResolveEntitlements(Store.GooglePlay, new LineItem { ProductId = "prod_123", PlanId = "price_456", OfferId = "offer-1" }));
        Assert.Empty(catalog.ResolveEntitlements(Store.AppStore, new LineItem { ProductId = "premium_monthly" }));
    }

    [Fact]
    public async Task Save_with_a_stale_version_is_refused()
    {
        var store = await CreateStoreAsync(TestData.Catalog("v1"));
        Assert.True(await store.SaveCatalogAsync(EntitlementCatalog.Empty, "v1"));

        var saved = await store.SaveCatalogAsync(TestData.Catalog(), "v1");

        Assert.False(saved);
        Assert.Empty((await store.GetCatalogAsync()).Features);
    }

    [Fact]
    public async Task Parallel_saves_with_one_expected_version_succeed_once()
    {
        var store = await CreateStoreAsync(TestData.Catalog("v1"));

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(async () =>
            (Key: $"f-{i:D2}", Saved: await store.SaveCatalogAsync(EntitlementCatalog.Create([new FeatureDefinition($"f-{i:D2}")], [], []), "v1")))));

        var winner = Assert.Single(results, r => r.Saved);
        Assert.Equal(winner.Key, Assert.Single((await store.GetCatalogAsync()).Features).Key);
    }

    private static void AssertSameDefinitions(EntitlementCatalog expected, EntitlementCatalog actual)
    {
        Assert.Equal(expected.Features, actual.Features);
        Assert.Equal(expected.Entitlements.Count, actual.Entitlements.Count);
        foreach (var (e, a) in expected.Entitlements.Zip(actual.Entitlements))
        {
            Assert.Equal(e.Key, a.Key);
            Assert.Equal(e.DisplayName, a.DisplayName);
            Assert.Equal(e.FeatureKeys, a.FeatureKeys);
        }

        Assert.Equal(expected.Products.Count, actual.Products.Count);
        foreach (var (e, a) in expected.Products.Zip(actual.Products))
        {
            Assert.Equal(e.Product, a.Product);
            Assert.Equal(e.DisplayName, a.DisplayName);
            Assert.Equal(e.EntitlementKeys, a.EntitlementKeys);
        }
    }
}
