using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// An <see cref="IEntitlementCatalogStore"/> through the host's <see cref="DbContext"/>: one row with a
/// version and the definitions as JSON. Use the catalog store class of the package for your database,
/// for example <c>PostgreSqlEntitlementCatalogStore</c>. A save is one statement with a version check.
/// Like <see cref="EntityFrameworkEntitlementStore"/>, it never calls
/// <see cref="DbContext.SaveChanges()"/> and joins <c>Database.CurrentTransaction</c> when there is one.
/// </summary>
public abstract class EntityFrameworkEntitlementCatalogStore : IEntitlementCatalogStore
{
    // Stored version + seed version pairs that were logged, so event 6011 is written once for each pair in a process.
    private static readonly ConcurrentDictionary<string, bool> Warned = new(StringComparer.Ordinal);

    private readonly DbContext context;
    private readonly EntitlementsSql sql;
    private readonly EntitlementCatalog? seed;
    private readonly EntitlementCatalogCache? cache;
    private readonly ILogger logger;

    /// <summary>Creates the store for the dialect of a provider package.</summary>
    /// <exception cref="StoreConfigurationException">The provider is not the one of the dialect, or the model has no entitlements tables of that dialect.</exception>
    private protected EntityFrameworkEntitlementCatalogStore(DbContext context, EntitlementsDialect dialect, EntitlementCatalog? seed, EntitlementCatalogCache? cache, ILogger? logger)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        sql = dialect.For(context);
        this.context = context;
        this.seed = seed;
        this.cache = cache;
        this.logger = logger ?? NullLogger.Instance;
    }

    /// <inheritdoc />
    /// <exception cref="StoreConfigurationException">The stored catalog is not valid.</exception>
    public async ValueTask<EntitlementCatalog> GetCatalogAsync(CancellationToken ct = default)
    {
        var row = await ReadAsync(ct).ConfigureAwait(false);
        if (row is null)
        {
            if (seed is null)
            {
                return EntitlementCatalog.Empty;
            }

            // Parallel seeds: the insert skips a stored row, so the first one stays; every caller reads that one.
            await InsertAsync(seed.Version, EntitlementsJson.WriteCatalog(seed), ct).ConfigureAwait(false);
            row = await ReadAsync(ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The entitlement catalog row was removed during the seed.");
        }

        var catalog = EntitlementsJson.ReadCatalog(row.Definition, row.Version);
        if (seed is not null
            && (seed.Features.Count > 0 || seed.Entitlements.Count > 0 || seed.Products.Count > 0)
            && !string.Equals(EntitlementsJson.WriteCatalog(seed, sorted: true), EntitlementsJson.WriteCatalog(catalog, sorted: true), StringComparison.Ordinal)
            && Warned.TryAdd(catalog.Version + "\n" + seed.Version, true))
        {
            EntitlementsEfLog.CatalogDiffersFromSeed(logger, catalog.Version);
        }

        return catalog;
    }

    /// <inheritdoc />
    /// <remarks>
    /// One <c>UPDATE … WHERE version = expectedVersion</c>. When no catalog is stored,
    /// <paramref name="expectedVersion"/> <c>empty</c> (the version of <see cref="EntitlementCatalog.Empty"/>)
    /// inserts it. Without a host transaction, a save calls <see cref="EntitlementCatalogCache.Invalidate"/>
    /// at once. Inside <c>Database.CurrentTransaction</c> it does not touch the cache, because the save
    /// is not committed yet: call <see cref="EntitlementCatalogCache.Invalidate"/> after your commit
    /// (not after a rollback). Until then, this process sees the save after
    /// <see cref="EntitlementOptions.CatalogCacheDuration"/>, as other instances do.
    /// </remarks>
    public async Task<bool> SaveCatalogAsync(EntitlementCatalog catalog, string expectedVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(expectedVersion);
        var version = Guid.NewGuid().ToString("N");
        var definition = EntitlementsJson.WriteCatalog(catalog);

        var saved = await context.Set<CatalogEntity>()
            .Where(c => c.Id == CatalogEntity.SingleId && c.Version == expectedVersion)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Version, version).SetProperty(c => c.Definition, definition), ct)
            .ConfigureAwait(false);
        if (saved == 0 && string.Equals(expectedVersion, EntitlementCatalog.Empty.Version, StringComparison.Ordinal))
        {
            saved = await InsertAsync(version, definition, ct).ConfigureAwait(false);
        }

        if (saved == 0)
        {
            return false;
        }

        // Inside a host transaction the save is not committed yet: a reload now would cache the old
        // catalog, or a catalog that a rollback removes. The host invalidates after its commit.
        if (context.Database.CurrentTransaction is null)
        {
            cache?.Invalidate();
        }

        return true;
    }

    private Task<CatalogEntity?> ReadAsync(CancellationToken ct) =>
        context.Set<CatalogEntity>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == CatalogEntity.SingleId, ct);

    private Task<int> InsertAsync(string version, string definition, CancellationToken ct) =>
        context.Database.ExecuteSqlRawAsync(
            sql.InsertCatalog,
            EntitlementsSql.Parameters(context, sql.CatalogColumns, new CatalogEntity { Id = CatalogEntity.SingleId, Version = version, Definition = definition }),
            ct);
}
