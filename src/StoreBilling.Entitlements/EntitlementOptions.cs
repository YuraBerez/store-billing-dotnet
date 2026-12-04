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

    /// <summary>
    /// The environments from which a snapshot can grant access. Default: Production and Sandbox.
    /// A snapshot that removes access from a stored grant is stored from any environment.
    /// </summary>
    public StoreEnvironments AcceptedEnvironments { get; set; } = StoreEnvironments.Production | StoreEnvironments.Sandbox;

    /// <summary>
    /// When <see langword="true"/> (the default), a snapshot grants access only when its account token
    /// matches the token of the subject. Set it to <see langword="false"/> only when the app does not
    /// send an account token with the purchase; one purchase still binds to one subject.
    /// </summary>
    public bool RequireAccountToken { get; set; } = true;
}
