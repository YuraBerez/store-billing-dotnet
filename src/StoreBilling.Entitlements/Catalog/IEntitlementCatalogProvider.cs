namespace StoreBilling.Entitlements;

/// <summary>Gives the current entitlement catalog.</summary>
public interface IEntitlementCatalogProvider
{
    /// <summary>Returns the current catalog.</summary>
    /// <param name="ct">Cancels the read.</param>
    ValueTask<EntitlementCatalog> GetCatalogAsync(CancellationToken ct = default);
}

/// <summary>
/// A catalog that an admin UI can edit. A save replaces the whole catalog: the catalog is small,
/// and one version check covers every edit. A store that is not
/// <see cref="InMemoryEntitlementCatalogStore"/> calls <see cref="EntitlementCatalogCache.Invalidate"/>
/// after a save, so this process sees the new catalog at once.
/// </summary>
public interface IEntitlementCatalogStore : IEntitlementCatalogProvider
{
    /// <summary>
    /// Saves <paramref name="catalog"/> with a new version if <paramref name="expectedVersion"/> is
    /// the stored version.
    /// </summary>
    /// <param name="catalog">The new catalog. Its own version is not used.</param>
    /// <param name="expectedVersion">The version that the caller read.</param>
    /// <param name="ct">Cancels the save.</param>
    /// <returns><see langword="false"/> when someone saved first (the stored version is different).</returns>
    Task<bool> SaveCatalogAsync(EntitlementCatalog catalog, string expectedVersion, CancellationToken ct = default);
}
