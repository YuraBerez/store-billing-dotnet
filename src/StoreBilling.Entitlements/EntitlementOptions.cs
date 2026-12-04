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
    /// The environments from which a snapshot can grant access. Default: Production and Sandbox,
    /// because App Review buys in Sandbox against the production server. The cost: on a production
    /// server, every TestFlight tester and every sandbox tester account gets real access without
    /// paying, bound to their production account. If that is not acceptable, set it to
    /// <see cref="StoreEnvironments.Production"/> (App Review purchases then give no access on that
    /// server), or check <see cref="StoreGrant.Environment"/> in the host. A snapshot that removes
    /// access from a stored grant is stored from any environment.
    /// </summary>
    public StoreEnvironments AcceptedEnvironments { get; set; } = StoreEnvironments.Production | StoreEnvironments.Sandbox;

    /// <summary>
    /// When <see langword="true"/> (the default), a snapshot grants access only when its account token
    /// matches the token of the subject. Set it to <see langword="false"/> only when the app does not
    /// send an account token with the purchase; one purchase still binds to one subject.
    /// </summary>
    public bool RequireAccountToken { get; set; } = true;
}
