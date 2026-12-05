using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>Selects the EF Core store in <see cref="EntitlementsBuilder"/>.</summary>
public static class EntityFrameworkEntitlementsBuilderExtensions
{
    /// <summary>
    /// Registers <see cref="EntityFrameworkEntitlementStore"/> as <see cref="IEntitlementStore"/> and
    /// <see cref="EntityFrameworkEntitlementCatalogStore"/> as <see cref="IEntitlementCatalogStore"/>
    /// and <see cref="IEntitlementCatalogProvider"/>, all scoped over the registered
    /// <typeparamref name="TContext"/>, and <see cref="IEntitlementAdminQueries"/> as the registered
    /// <see cref="IEntitlementStore"/> (scoped). Services that are already registered are kept. The model of
    /// <typeparamref name="TContext"/> must call
    /// <see cref="EntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlements"/>; PostgreSQL only.
    /// </summary>
    /// <typeparam name="TContext">The host's context, registered in the service collection (for example with <c>AddDbContext</c>).</typeparam>
    /// <param name="builder">The entitlements builder.</param>
    /// <param name="seedCatalogIfEmpty">
    /// <see langword="true"/>: the in-code catalog is written when the database has no catalog, and a
    /// stored catalog with other definitions logs a Warning (event 6011, once for each stored version
    /// and seed version in a process). <see langword="false"/>: the in-code catalog is not used.
    /// A host that edits the catalog at run time (for example in an admin tool) and keeps the seed for
    /// an empty database gets this Warning after each edit, because the in-code catalog is then older.
    /// To hide it, filter the log category
    /// <c>StoreBilling.Entitlements.EntityFrameworkCore.EntityFrameworkEntitlementCatalogStore</c>
    /// (6011 is its only event), for example
    /// <c>builder.Logging.AddFilter("StoreBilling.Entitlements.EntityFrameworkCore.EntityFrameworkEntitlementCatalogStore", LogLevel.Error)</c>.
    /// </param>
    /// <returns>The same builder.</returns>
    public static EntitlementsBuilder UseEntityFrameworkCoreStore<TContext>(this EntitlementsBuilder builder, bool seedCatalogIfEmpty = true)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        services.TryAddScoped<IEntitlementStore>(provider => new EntityFrameworkEntitlementStore(provider.GetRequiredService<TContext>()));
        services.TryAddScoped<IEntitlementAdminQueries>(provider =>
            (provider.GetRequiredService<IEntitlementStore>() as IEntitlementAdminQueries)!);
        services.TryAddScoped(provider => new EntityFrameworkEntitlementCatalogStore(
            provider.GetRequiredService<TContext>(),
            seedCatalogIfEmpty ? provider.GetRequiredService<InCodeEntitlementCatalog>().Catalog : null,
            provider.GetRequiredService<EntitlementCatalogCache>(),
            (provider.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger<EntityFrameworkEntitlementCatalogStore>()));
        services.TryAddScoped<IEntitlementCatalogStore>(provider => provider.GetRequiredService<EntityFrameworkEntitlementCatalogStore>());
        services.TryAddScoped<IEntitlementCatalogProvider>(provider => provider.GetRequiredService<EntityFrameworkEntitlementCatalogStore>());
        return builder;
    }
}
