namespace StoreBilling;

/// <summary>Store-neutral state of a subscription.</summary>
/// <remarks>New store states can be added in minor versions; use a <c>default</c> branch when you switch on this enum.</remarks>
public enum SubscriptionStatus
{
    /// <summary>The state could not be mapped; see the raw store data.</summary>
    Unknown,

    /// <summary>The purchase is not complete yet (for example, a pending payment).</summary>
    Pending,

    /// <summary>Paid and within the current period. A canceled subscription stays active until it expires.</summary>
    Active,

    /// <summary>Renewal failed, but the store still grants access until the grace period ends.</summary>
    GracePeriod,

    /// <summary>Renewal failed and the store is retrying the payment; no access.</summary>
    OnHold,

    /// <summary>Paused by the user; resumes later.</summary>
    Paused,

    /// <summary>The period ended and the subscription did not renew.</summary>
    Expired,

    /// <summary>Access removed by the store or the developer before the period ended.</summary>
    Revoked,

    /// <summary>The purchase was refunded.</summary>
    Refunded,
}
