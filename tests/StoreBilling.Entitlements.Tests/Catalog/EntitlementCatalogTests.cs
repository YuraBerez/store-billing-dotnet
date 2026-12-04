using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Catalog;

public class EntitlementCatalogTests
{
    [Fact]
    public void Create_keeps_the_definitions_and_the_given_version()
    {
        var catalog = TestData.Catalog("v7");

        Assert.Equal("v7", catalog.Version);
        Assert.Equal(3, catalog.Features.Count);
        Assert.Equal(2, catalog.Entitlements.Count);
        Assert.Equal(5, catalog.Products.Count);
    }

    [Fact]
    public void Create_without_a_version_makes_a_new_one_each_time()
    {
        var first = TestData.Catalog(version: null);
        var second = TestData.Catalog(version: null);

        Assert.False(string.IsNullOrWhiteSpace(first.Version));
        Assert.NotEqual(first.Version, second.Version);
    }

    [Fact]
    public void Empty_has_no_definitions()
    {
        Assert.Empty(EntitlementCatalog.Empty.Features);
        Assert.Empty(EntitlementCatalog.Empty.Entitlements);
        Assert.Empty(EntitlementCatalog.Empty.Products);
        Assert.Empty(EntitlementCatalog.Empty.ResolveEntitlements(Store.AppStore, new LineItem { ProductId = "premium_monthly" }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Premium")]
    [InlineData("-premium")]
    [InlineData("premium plan")]
    [InlineData("premium/plan")]
    [InlineData("a1234567890123456789012345678901234567890123456789012345678901234")]
    public void Create_rejects_a_bad_key(string key)
    {
        Assert.Throws<StoreConfigurationException>(() => EntitlementCatalog.Create([new FeatureDefinition(key)], [], []));
        Assert.Throws<StoreConfigurationException>(() => EntitlementCatalog.Create([], [new EntitlementDefinition(key)], []));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("premium")]
    [InlineData("premium.plus_v2-eu")]
    [InlineData("0premium")]
    [InlineData("a123456789012345678901234567890123456789012345678901234567890123")]
    public void Create_accepts_a_good_key(string key)
    {
        var catalog = EntitlementCatalog.Create([new FeatureDefinition(key)], [new EntitlementDefinition(key) { FeatureKeys = [key] }], []);

        Assert.Equal(key, Assert.Single(catalog.Features).Key);
    }

    [Fact]
    public void Create_rejects_duplicates()
    {
        Assert.Throws<StoreConfigurationException>(() => EntitlementCatalog.Create(
            [new FeatureDefinition("no_ads"), new FeatureDefinition("no_ads")], [], []));
        Assert.Throws<StoreConfigurationException>(() => EntitlementCatalog.Create(
            [], [new EntitlementDefinition("premium"), new EntitlementDefinition("premium")], []));
        Assert.Throws<StoreConfigurationException>(() => EntitlementCatalog.Create(
            [new FeatureDefinition("no_ads")], [new EntitlementDefinition("premium") { FeatureKeys = ["no_ads", "no_ads"] }], []));
        var product = new ProductRef { Store = Store.AppStore, ProductId = "premium_monthly" };
        Assert.Throws<StoreConfigurationException>(() => EntitlementCatalog.Create(
            [], [new EntitlementDefinition("premium")], [new ProductMapping(product), new ProductMapping(product with { })]));
        Assert.Throws<StoreConfigurationException>(() => EntitlementCatalog.Create(
            [], [new EntitlementDefinition("premium")], [new ProductMapping(product) { EntitlementKeys = ["premium", "premium"] }]));
    }

    [Fact]
    public void Create_rejects_unknown_references()
    {
        var error = Assert.Throws<StoreConfigurationException>(() => EntitlementCatalog.Create(
            [], [new EntitlementDefinition("premium") { FeatureKeys = ["no_ads"] }], []));
        Assert.Contains("no_ads", error.Message, StringComparison.Ordinal);

        error = Assert.Throws<StoreConfigurationException>(() => EntitlementCatalog.Create(
            [], [], [new ProductMapping(new ProductRef { Store = Store.AppStore, ProductId = "premium_monthly" }) { EntitlementKeys = ["premium"] }]));
        Assert.Contains("premium", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_rejects_empty_product_values_and_null_items()
    {
        Assert.Throws<StoreConfigurationException>(() => EntitlementCatalog.Create(
            [], [], [new ProductMapping(new ProductRef { Store = Store.AppStore, ProductId = " " })]));
        Assert.Throws<StoreConfigurationException>(() => EntitlementCatalog.Create(
            [], [], [new ProductMapping(new ProductRef { Store = Store.GooglePlay, ProductId = "premium", PlanId = "" })]));
        Assert.Throws<StoreConfigurationException>(() => EntitlementCatalog.Create(
            [], [], [new ProductMapping(new ProductRef { Store = Store.GooglePlay, ProductId = "premium", OfferId = "" })]));
        Assert.Throws<StoreConfigurationException>(() => EntitlementCatalog.Create([null!], [], []));
        Assert.Throws<StoreConfigurationException>(() => EntitlementCatalog.Create([], [], [], version: " "));
        Assert.Throws<ArgumentNullException>(() => EntitlementCatalog.Create(null!, [], []));
    }

    [Fact]
    public void ResolveEntitlements_is_the_union_of_every_matching_mapping()
    {
        var catalog = TestData.Catalog();

        var yearly = catalog.ResolveEntitlements(Store.GooglePlay, new LineItem { ProductId = "premium", PlanId = "yearly" });
        var monthly = catalog.ResolveEntitlements(Store.GooglePlay, new LineItem { ProductId = "premium", PlanId = "monthly" });

        Assert.Equal(["premium", "pro"], yearly.Order(StringComparer.Ordinal));
        Assert.Equal(["premium"], monthly);
    }

    [Fact]
    public void ResolveEntitlements_checks_the_store_and_the_product()
    {
        var catalog = TestData.Catalog();

        Assert.Empty(catalog.ResolveEntitlements(Store.AppStore, new LineItem { ProductId = "premium" }));
        Assert.Empty(catalog.ResolveEntitlements(Store.GooglePlay, new LineItem { ProductId = "premium_monthly" }));
        Assert.Empty(catalog.ResolveEntitlements(Store.GooglePlay, new LineItem { ProductId = "PREMIUM" }));
        Assert.Empty(catalog.ResolveEntitlements(Store.GooglePlay, new LineItem { ProductId = "trial_only" }));
        Assert.Equal(["premium"], catalog.ResolveEntitlements(Store.AppStore, new LineItem { ProductId = "premium_monthly" }));
    }

    [Fact]
    public void ResolveFeatures_is_the_union_and_ignores_unknown_entitlements()
    {
        var catalog = TestData.Catalog();

        var features = catalog.ResolveFeatures(["premium", "pro", "gone"]);

        Assert.Equal(["export", "no_ads", "offline_maps"], features.Order(StringComparer.Ordinal));
        Assert.Empty(catalog.ResolveFeatures([]));
    }

    [Fact]
    public void Finds_an_entitlement_by_key()
    {
        var catalog = TestData.Catalog();

        Assert.True(catalog.ContainsEntitlement("premium"));
        Assert.False(catalog.ContainsEntitlement("gone"));
    }
}
