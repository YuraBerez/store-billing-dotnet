using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>The registrations of the <c>Use…Store</c> methods of the provider packages.</summary>
internal static class EntitlementsStoreRegistration
{
    /// <summary>
    /// Registers the store as <see cref="IEntitlementStore"/>, <see cref="IEntitlementAdminQueries"/> and
    /// <see cref="ISubscriptionEventQueries"/> and <see cref="ISubscriptionStatisticsQueries"/> (the registered store), and the catalog store as <see cref="EntityFrameworkEntitlementCatalogStore"/>,
    /// <see cref="IEntitlementCatalogStore"/> and <see cref="IEntitlementCatalogProvider"/>, all scoped over
    /// <typeparamref name="TContext"/>. Services that are already registered are kept. The log category of
    /// the catalog store stays <see cref="EntityFrameworkEntitlementCatalogStore"/> for each database.
    /// </summary>
    public static EntitlementsBuilder Add<TContext>(
        EntitlementsBuilder builder,
        bool seedCatalogIfEmpty,
        Func<DbContext, EntityFrameworkEntitlementStore> createStore,
        Func<DbContext, EntitlementCatalog?, EntitlementCatalogCache, ILogger, EntityFrameworkEntitlementCatalogStore> createCatalogStore)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        services.TryAddScoped<IEntitlementStore>(provider => createStore(provider.GetRequiredService<TContext>()));
        services.TryAddScoped<IEntitlementAdminQueries>(provider =>
            (provider.GetRequiredService<IEntitlementStore>() as IEntitlementAdminQueries)!);
        services.TryAddScoped<ISubscriptionEventQueries>(provider =>
            (provider.GetRequiredService<IEntitlementStore>() as ISubscriptionEventQueries)!);
        services.TryAddScoped<ISubscriptionStatisticsQueries>(provider =>
            (provider.GetRequiredService<IEntitlementStore>() as ISubscriptionStatisticsQueries)!);
        services.TryAddScoped(provider => createCatalogStore(
            provider.GetRequiredService<TContext>(),
            seedCatalogIfEmpty ? provider.GetRequiredService<InCodeEntitlementCatalog>().Catalog : null,
            provider.GetRequiredService<EntitlementCatalogCache>(),
            (provider.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger<EntityFrameworkEntitlementCatalogStore>()));
        services.TryAddScoped<IEntitlementCatalogStore>(provider => provider.GetRequiredService<EntityFrameworkEntitlementCatalogStore>());
        services.TryAddScoped<IEntitlementCatalogProvider>(provider => provider.GetRequiredService<EntityFrameworkEntitlementCatalogStore>());
        return builder;
    }
}
