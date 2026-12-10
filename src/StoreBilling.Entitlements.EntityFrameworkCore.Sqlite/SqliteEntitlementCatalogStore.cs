using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>The <see cref="EntityFrameworkEntitlementCatalogStore"/> on SQLite.</summary>
public sealed class SqliteEntitlementCatalogStore : EntityFrameworkEntitlementCatalogStore
{
    /// <summary>Creates the store.</summary>
    /// <param name="context">The host's context with the entitlements model.</param>
    /// <param name="seed">
    /// The catalog to write when the database has none (for example the in-code catalog); it never
    /// replaces a stored catalog. When the stored catalog has other definitions, the first load logs a
    /// Warning (event 6011). <see langword="null"/>: an empty database gives <see cref="EntitlementCatalog.Empty"/>.
    /// </param>
    /// <param name="cache">
    /// The cache that the entitlement service reads; a save outside a host transaction calls
    /// <see cref="EntitlementCatalogCache.Invalidate"/> (see <see cref="EntityFrameworkEntitlementCatalogStore.SaveCatalogAsync"/>).
    /// </param>
    /// <param name="logger">The logger; <see langword="null"/> writes nothing.</param>
    /// <exception cref="StoreConfigurationException">The provider is not SQLite, or the model has no entitlements tables for SQLite.</exception>
    public SqliteEntitlementCatalogStore(DbContext context, EntitlementCatalog? seed = null, EntitlementCatalogCache? cache = null, ILogger? logger = null)
        : base(context, SqliteEntitlementsDialect.Instance, seed, cache, logger)
    {
    }
}
