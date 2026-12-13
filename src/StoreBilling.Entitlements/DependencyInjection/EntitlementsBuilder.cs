using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace StoreBilling.Entitlements;

/// <summary>
/// Builds the in-code catalog and selects the store. Get it in the callback of
/// <see cref="EntitlementsStoreBillingBuilderExtensions.AddEntitlements"/>.
/// </summary>
public sealed class EntitlementsBuilder
{
    private readonly List<FeatureDefinition> features = [];
    private readonly List<EntitlementDefinition> entitlements = [];
    private readonly List<ProductMapping> products = [];

    internal EntitlementsBuilder(IServiceCollection services)
    {
        Services = services;
    }

    /// <summary>The service collection, for store packages that extend this builder.</summary>
    public IServiceCollection Services { get; }

    /// <summary>Adds a feature.</summary>
    /// <param name="key">The feature key.</param>
    /// <param name="displayName">A name for an admin UI.</param>
    /// <returns>This builder.</returns>
    public EntitlementsBuilder AddFeature(string key, string? displayName = null)
    {
        features.Add(new FeatureDefinition(key) { DisplayName = displayName });
        return this;
    }

    /// <summary>Adds an entitlement that gives the features.</summary>
    /// <param name="key">The entitlement key.</param>
    /// <param name="featureKeys">The keys of features added with <see cref="AddFeature"/>.</param>
    /// <returns>This builder.</returns>
    public EntitlementsBuilder AddEntitlement(string key, params string[] featureKeys)
    {
        ArgumentNullException.ThrowIfNull(featureKeys);
        entitlements.Add(new EntitlementDefinition(key) { FeatureKeys = [.. featureKeys] });
        return this;
    }

    /// <summary>Maps every plan and offer of a store product to the entitlements.</summary>
    /// <param name="store">The store.</param>
    /// <param name="productId">The store product identifier.</param>
    /// <param name="entitlementKeys">The entitlement keys; none: the product is known but gives nothing.</param>
    /// <returns>This builder.</returns>
    public EntitlementsBuilder MapProduct(Store store, string productId, params string[] entitlementKeys) =>
        MapProduct(new ProductRef { Store = store, ProductId = productId }, entitlementKeys);

    /// <summary>Maps a store product, plan or offer to the entitlements.</summary>
    /// <param name="product">The product, with an optional plan and offer.</param>
    /// <param name="entitlementKeys">The entitlement keys; none: the product is known but gives nothing.</param>
    /// <returns>This builder.</returns>
    public EntitlementsBuilder MapProduct(ProductRef product, params string[] entitlementKeys)
    {
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(entitlementKeys);
        products.Add(new ProductMapping(product) { EntitlementKeys = [.. entitlementKeys] });
        return this;
    }

    /// <summary>
    /// Adds every definition of <paramref name="catalog"/>. Use it for a catalog that the host
    /// builds with <see cref="EntitlementCatalog.Create"/>, for example from its own configuration.
    /// </summary>
    /// <param name="catalog">The catalog.</param>
    /// <returns>This builder.</returns>
    public EntitlementsBuilder AddCatalog(EntitlementCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        features.AddRange(catalog.Features);
        entitlements.AddRange(catalog.Entitlements);
        products.AddRange(catalog.Products);
        return this;
    }

    /// <summary>Sets the options.</summary>
    /// <param name="configure">Sets the options.</param>
    /// <returns>This builder.</returns>
    public EntitlementsBuilder Configure(Action<EntitlementOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        Services.AddOptions<EntitlementOptions>().Configure(configure);
        return this;
    }

    /// <summary>
    /// Registers <see cref="InMemoryEntitlementStore"/> as <see cref="IEntitlementStore"/> and
    /// <see cref="InMemoryEntitlementCatalogStore"/> (with the in-code catalog) as
    /// <see cref="IEntitlementCatalogStore"/> and <see cref="IEntitlementCatalogProvider"/>, all
    /// singletons, and <see cref="IEntitlementAdminQueries"/> and <see cref="ISubscriptionEventQueries"/> and <see cref="ISubscriptionStatisticsQueries"/> (scoped) as the registered
    /// <see cref="IEntitlementStore"/>. Services that are already registered are kept. The data is lost on restart; do not use it with
    /// more than one instance.
    /// </summary>
    /// <returns>This builder.</returns>
    public EntitlementsBuilder UseInMemoryStore()
    {
        Services.TryAddSingleton<InMemoryEntitlementStore>();
        Services.TryAddSingleton<IEntitlementStore>(provider => provider.GetRequiredService<InMemoryEntitlementStore>());
        AddAdminQueries(Services);
        Services.TryAddSingleton(provider => new InMemoryEntitlementCatalogStore(
            provider.GetRequiredService<InCodeEntitlementCatalog>().Catalog,
            provider.GetRequiredService<EntitlementCatalogCache>()));
        Services.TryAddSingleton<IEntitlementCatalogStore>(provider => provider.GetRequiredService<InMemoryEntitlementCatalogStore>());
        Services.TryAddSingleton<IEntitlementCatalogProvider>(provider => provider.GetRequiredService<InMemoryEntitlementCatalogStore>());
        return this;
    }

    // The queries resolve the registered store, so they read the same store as the service (a host
    // store registered first is kept). A store without the interface gives null from GetService.
    private static void AddAdminQueries(IServiceCollection services)
    {
        services.TryAddScoped<IEntitlementAdminQueries>(provider =>
            (provider.GetRequiredService<IEntitlementStore>() as IEntitlementAdminQueries)!);
        services.TryAddScoped<ISubscriptionEventQueries>(provider =>
            (provider.GetRequiredService<IEntitlementStore>() as ISubscriptionEventQueries)!);
        services.TryAddScoped<ISubscriptionStatisticsQueries>(provider =>
            (provider.GetRequiredService<IEntitlementStore>() as ISubscriptionStatisticsQueries)!);
    }

    internal EntitlementCatalog BuildCatalog() => EntitlementCatalog.Create(features, entitlements, products);
}

/// <summary>
/// The catalog built in code by <see cref="EntitlementsBuilder"/>, registered as a singleton by
/// <see cref="EntitlementsStoreBillingBuilderExtensions.AddEntitlements"/>. A store that holds the
/// catalog in a database uses it as the seed of an empty database.
/// </summary>
public sealed class InCodeEntitlementCatalog
{
    internal InCodeEntitlementCatalog(EntitlementCatalog catalog)
    {
        Catalog = catalog;
    }

    /// <summary>The catalog.</summary>
    public EntitlementCatalog Catalog { get; }
}

/// <summary>A read-only catalog provider over one catalog.</summary>
internal sealed class StaticCatalogProvider(EntitlementCatalog catalog) : IEntitlementCatalogProvider
{
    public ValueTask<EntitlementCatalog> GetCatalogAsync(CancellationToken ct = default) => ValueTask.FromResult(catalog);
}
