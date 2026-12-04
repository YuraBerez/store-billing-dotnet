using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace StoreBilling.Entitlements;

/// <summary>
/// Keeps the loaded catalog for <see cref="EntitlementOptions.CatalogCacheDuration"/>. One instance
/// for each process (a singleton in DI). A new load with the same <see cref="EntitlementCatalog.Version"/>
/// keeps the loaded instance, so its lookups are built once for each version. Only the catalog is
/// cached, never an access result.
/// </summary>
public sealed class EntitlementCatalogCache
{
    private readonly TimeSpan duration;
    private readonly TimeProvider timeProvider;
    private readonly ILogger logger;
    private Entry? entry;
    private long generation;

    /// <summary>Creates the cache.</summary>
    /// <param name="options">The options.</param>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="logger">The logger; <see langword="null"/> writes nothing.</param>
    public EntitlementCatalogCache(IOptions<EntitlementOptions> options, TimeProvider timeProvider, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        duration = options.Value.CatalogCacheDuration;
        this.timeProvider = timeProvider;
        this.logger = logger ?? NullLogger.Instance;
    }

    /// <summary>
    /// Makes the next read load the catalog again. A catalog store calls it after a save, so this
    /// process sees the new catalog at once.
    /// </summary>
    public void Invalidate() => Interlocked.Increment(ref generation);

    internal async ValueTask<EntitlementCatalog> GetCatalogAsync(IEntitlementCatalogProvider provider, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        var current = Volatile.Read(ref entry);
        var currentGeneration = Interlocked.Read(ref generation);
        if (current is not null && current.Generation == currentGeneration && now - current.LoadedAt < duration)
        {
            return current.Catalog;
        }

        var loaded = await provider.GetCatalogAsync(ct).ConfigureAwait(false);
        var catalog = current is not null && string.Equals(current.Catalog.Version, loaded.Version, StringComparison.Ordinal)
            ? current.Catalog
            : loaded;
        if (!ReferenceEquals(catalog, current?.Catalog))
        {
            EntitlementsLog.CatalogLoaded(logger, catalog.Version);
        }

        // A load that started before Invalidate() can return the old catalog; do not keep it.
        if (Interlocked.Read(ref generation) == currentGeneration)
        {
            Volatile.Write(ref entry, new Entry(catalog, now, currentGeneration));
        }

        return catalog;
    }

    private sealed record Entry(EntitlementCatalog Catalog, DateTimeOffset LoadedAt, long Generation);
}
