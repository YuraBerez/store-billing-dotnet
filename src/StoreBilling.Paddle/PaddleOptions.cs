namespace StoreBilling.Paddle;

/// <summary>Options of the Paddle Billing package. Secrets are never logged.</summary>
public sealed class PaddleOptions
{
    private static readonly Uri LiveBaseUrl = new("https://api.paddle.com/");
    private static readonly Uri SandboxBaseUrl = new("https://sandbox-api.paddle.com/");

    /// <summary>
    /// The Paddle environment of this registration: <see cref="StoreEnvironment.Production"/> (live) or
    /// <see cref="StoreEnvironment.Sandbox"/>. Required. A Paddle webhook has no live flag, so this value
    /// is the only source of the environment. One registration serves one environment.
    /// </summary>
    public StoreEnvironment? Environment { get; set; }

    /// <summary>
    /// A Paddle API key (<c>pdl_live_apikey_…</c> or <c>pdl_sdbx_apikey_…</c>). The prefix must match
    /// <see cref="Environment"/>. Keys from before May 2025 have no <c>pdl_</c> prefix and are not accepted.
    /// </summary>
    public string ApiKey { get; set; } = "";

    /// <summary>
    /// The secret keys of the notification destination (<c>pdl_ntfset_…</c>). At least one. Add the new
    /// secret before you rotate the old one, so a delivery that carries either signature verifies.
    /// </summary>
    public IList<string> WebhookSecrets { get; } = [];

    /// <summary>
    /// The largest distance between the signed timestamp and the clock of the host. Default 5 seconds
    /// (the value of the Paddle libraries). More than zero and at most 1 hour. Keep the server clock on NTP.
    /// </summary>
    public TimeSpan WebhookTolerance { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The Paddle API version sent in the <c>Paddle-Version</c> header. Default 1.</summary>
    public int ApiVersion { get; set; } = 1;

    /// <summary>The key in <c>custom_data</c> that holds the account token of the host. Default <c>account_token</c>.</summary>
    public string AccountTokenCustomDataKey { get; set; } = "account_token";

    /// <summary>
    /// An absolute https base URL of the Paddle API, for tests or a proxy. When <see langword="null"/>, the
    /// host follows <see cref="Environment"/>: <c>https://api.paddle.com</c> or <c>https://sandbox-api.paddle.com</c>.
    /// </summary>
    public Uri? ApiBaseUrl { get; set; }

    internal Uri EffectiveApiBaseUrl =>
        ApiBaseUrl ?? (Environment == StoreEnvironment.Production ? LiveBaseUrl : SandboxBaseUrl);
}
