namespace StoreBilling.Entitlements;

/// <summary>Options of the entitlements package.</summary>
public sealed class EntitlementOptions
{
    /// <summary>
    /// How long a loaded catalog is used before it is read again. Default 30 seconds. A save through
    /// a catalog store in this process is seen at once; other instances see it after this time.
    /// <see cref="TimeSpan.Zero"/> reads the catalog on every access check.
    /// </summary>
    public TimeSpan CatalogCacheDuration { get; set; } = TimeSpan.FromSeconds(30);
}
