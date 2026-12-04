using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Storage;

/// <summary>The behavior every <see cref="IEntitlementCatalogStore"/> must have.</summary>
public abstract class EntitlementCatalogStoreContract
{
    /// <summary>Creates a store that holds <paramref name="initial"/>.</summary>
    protected abstract Task<IEntitlementCatalogStore> CreateStoreAsync(EntitlementCatalog initial);

    [Fact]
    public async Task Returns_the_stored_catalog()
    {
        var store = await CreateStoreAsync(TestData.Catalog("v1"));

        var catalog = await store.GetCatalogAsync();

        Assert.Equal("v1", catalog.Version);
        Assert.Equal(5, catalog.Products.Count);
    }

    [Fact]
    public async Task Save_with_the_stored_version_replaces_the_catalog_and_changes_the_version()
    {
        var store = await CreateStoreAsync(TestData.Catalog("v1"));
        var edited = EntitlementCatalog.Create([new FeatureDefinition("no_ads")], [new EntitlementDefinition("premium") { FeatureKeys = ["no_ads"] }], [], "v1");

        var saved = await store.SaveCatalogAsync(edited, "v1");

        Assert.True(saved);
        var catalog = await store.GetCatalogAsync();
        Assert.NotEqual("v1", catalog.Version);
        Assert.Equal("no_ads", Assert.Single(catalog.Features).Key);
        Assert.Empty(catalog.Products);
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
}
