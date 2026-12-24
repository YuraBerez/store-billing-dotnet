namespace StoreBilling;

/// <summary>The store that sold a subscription or a purchase.</summary>
/// <remarks>New stores can be added in minor versions; use a <c>default</c> branch when you switch on this enum.</remarks>
public enum Store
{
    /// <summary>Apple App Store.</summary>
    AppStore,

    /// <summary>Google Play.</summary>
    GooglePlay,

    /// <summary>Stripe (web payments).</summary>
    Stripe,

    /// <summary>Paddle Billing (web payments, Paddle as merchant of record).</summary>
    Paddle,
}
