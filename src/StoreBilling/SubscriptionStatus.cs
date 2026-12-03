namespace StoreBilling;

/// <summary>Store-neutral state of a subscription.</summary>
public enum SubscriptionStatus
{
    /// <summary>Paid and within the current period.</summary>
    Active,

    /// <summary>Renewal failed, but the store still grants access while it retries.</summary>
    GracePeriod,

    /// <summary>Renewal failed and the grace period ended; the store is still retrying, no access.</summary>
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
