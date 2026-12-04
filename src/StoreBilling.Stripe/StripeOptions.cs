namespace StoreBilling.Stripe;

/// <summary>Settings for the Stripe package.</summary>
public sealed class StripeOptions
{
    /// <summary>
    /// The Stripe API key (required): a restricted key (<c>rk_live_…</c> or <c>rk_test_…</c>, recommended,
    /// read-only) or a secret key (<c>sk_live_…</c> or <c>sk_test_…</c>). The key mode sets the accepted
    /// environment: a live key accepts only live events, a test key only test events. Keep it in a
    /// secret store; the library never logs it.
    /// </summary>
    public string SecretKey { get; set; } = "";

    /// <summary>
    /// The signing secrets of the webhook endpoint (<c>whsec_…</c>, at least one). Add two during a
    /// secret rotation: a signature that matches any of them is accepted.
    /// </summary>
    public IList<string> WebhookSecrets { get; } = [];

    /// <summary>
    /// The largest accepted difference between the signed webhook timestamp and the clock, in the
    /// past or in the future. Default 5 minutes; more than 0 and at most 1 hour. Keep the server clock
    /// on NTP.
    /// </summary>
    public TimeSpan WebhookTolerance { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The Stripe API version that the library sends with each request. Default <see cref="StripeApiVersion.Default"/>.</summary>
    public string ApiVersion { get; set; } = StripeApiVersion.Default;

    /// <summary>
    /// The metadata key on a subscription or a PaymentIntent that holds the account token of the host
    /// (1 to 40 characters). Default <c>account_token</c>.
    /// </summary>
    public string AccountTokenMetadataKey { get; set; } = "account_token";

    /// <summary>The base URL of the Stripe API. Must use https.</summary>
    public Uri ApiBaseUrl { get; set; } = new("https://api.stripe.com/");
}
