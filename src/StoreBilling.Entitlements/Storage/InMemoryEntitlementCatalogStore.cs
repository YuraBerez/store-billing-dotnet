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
    public InMemoryEntitlementCatalogStore(EntitlementCatalog? catalog = null)
        : this(catalog, null)
    {
    }

    internal InMemoryEntitlementCatalogStore(EntitlementCatalog? catalog, EntitlementCatalogCache? cache)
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
