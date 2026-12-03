namespace StoreBilling.AppStore;

/// <summary>Settings for the App Store package.</summary>
public sealed class AppStoreOptions
{
    /// <summary>The bundle ID of the app (required). Signed data for another bundle ID is rejected.</summary>
    public string BundleId { get; set; } = "";

    /// <summary>
    /// The Apple ID of the app in the App Store. Required when <see cref="AcceptedEnvironments"/>
    /// contains Production: a Production notification must carry this value.
    /// </summary>
    public long? AppAppleId { get; set; }

    /// <summary>The issuer ID of the App Store Server API key. Set all three API credentials or none.</summary>
    public string IssuerId { get; set; } = "";

    /// <summary>The key ID of the App Store Server API key. Set all three API credentials or none.</summary>
    public string KeyId { get; set; } = "";

    /// <summary>
    /// The App Store Server API private key: PKCS#8 PEM (the <c>.p8</c> file), P-256. Set all three
    /// API credentials or none. A host that only verifies signed data sets none.
    /// </summary>
    public string PrivateKeyPem { get; set; } = "";

    /// <summary>The environments to accept. Data from another environment is rejected.</summary>
    public StoreEnvironments AcceptedEnvironments { get; set; } = StoreEnvironments.Production | StoreEnvironments.Sandbox;

    /// <summary>
    /// When <see langword="false"/> (default), the certificate chain is validated at the
    /// <c>signedDate</c> of the payload, without a revocation check. When <see langword="true"/>,
    /// the chain is validated at the current time with an online revocation (OCSP) check. If the
    /// check cannot complete, verification fails with a transient <see cref="StoreApiException"/>.
    /// </summary>
    public bool EnableOnlineChecks { get; set; }

    /// <summary>The time limit for one online revocation check.</summary>
    public TimeSpan OnlineCheckTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// DER-encoded root certificates to trust. When empty (default), only the embedded Apple Root
    /// CA - G3 is trusted. When not empty, only these roots are trusted.
    /// </summary>
    public IList<byte[]> RootCertificates { get; } = [];

    /// <summary>The base URL of the Production App Store Server API.</summary>
    public Uri ProductionBaseUrl { get; set; } = new("https://api.storekit.apple.com/");

    /// <summary>The base URL of the Sandbox App Store Server API.</summary>
    public Uri SandboxBaseUrl { get; set; } = new("https://api.storekit-sandbox.apple.com/");
}
