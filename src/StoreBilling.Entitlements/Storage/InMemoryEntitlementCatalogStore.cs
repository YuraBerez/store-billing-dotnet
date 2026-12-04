namespace StoreBilling.Entitlements;

/// <summary>
/// An <see cref="IEntitlementCatalogStore"/> in process memory, for tests, samples and hosts with
/// one instance. The data is lost on restart; do not use it with more than one instance. Thread-safe.
/// </summary>
public sealed class InMemoryEntitlementCatalogStore : IEntitlementCatalogStore
{
    private readonly object sync = new();
    private readonly EntitlementCatalogCache? cache;
    private EntitlementCatalog current;

    /// <summary>Creates the store.</summary>
    /// <param name="catalog">The first catalog; <see langword="null"/> is <see cref="EntitlementCatalog.Empty"/>.</param>
    /// <param name="cache">
    /// The cache that the entitlement service reads. After a save, the store calls
    /// <see cref="EntitlementCatalogCache.Invalidate"/>, so this process sees the new catalog at once.
    /// <see cref="EntitlementsBuilder.UseInMemoryStore"/> passes the registered cache. Without a cache,
    /// the service sees a save after <see cref="EntitlementOptions.CatalogCacheDuration"/>.
    /// </param>
    public InMemoryEntitlementCatalogStore(EntitlementCatalog? catalog = null, EntitlementCatalogCache? cache = null)
    {
        current = catalog ?? EntitlementCatalog.Empty;
        this.cache = cache;
    }

    /// <inheritdoc />
    public ValueTask<EntitlementCatalog> GetCatalogAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            return ValueTask.FromResult(current);
        }
    }

    /// <inheritdoc />
    public Task<bool> SaveCatalogAsync(EntitlementCatalog catalog, string expectedVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(expectedVersion);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            if (!string.Equals(current.Version, expectedVersion, StringComparison.Ordinal))
            {
                return Task.FromResult(false);
            }

            current = EntitlementCatalog.Create(catalog.Features, catalog.Entitlements, catalog.Products);
        }

        cache?.Invalidate();
        return Task.FromResult(true);
    }
}
