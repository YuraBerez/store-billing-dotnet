namespace StoreBilling;

/// <summary>Store-neutral kind of a store notification.</summary>
/// <remarks>New kinds can be added in minor versions; use a <c>default</c> branch when you switch on this enum.</remarks>
public enum NotificationKind
{
    /// <summary>The notification type is not mapped; see the raw type.</summary>
    Unknown,

    /// <summary>A test notification.</summary>
    Test,

    /// <summary>A new subscription or a resubscription.</summary>
    SubscriptionPurchased,

    /// <summary>The subscription renewed.</summary>
    SubscriptionRenewed,

    /// <summary>The subscription renewed after a billing problem.</summary>
    SubscriptionRecovered,

    /// <summary>The user turned automatic renewal off.</summary>
    SubscriptionRenewalDisabled,

    /// <summary>The user turned automatic renewal on.</summary>
    SubscriptionRenewalEnabled,

    /// <summary>The user changed the plan.</summary>
    SubscriptionPlanChanged,

    /// <summary>A renewal failed.</summary>
    SubscriptionRenewalFailed,

    /// <summary>The subscription entered a grace period.</summary>
    SubscriptionInGracePeriod,

    /// <summary>The grace period ended.</summary>
    SubscriptionGracePeriodExpired,

    /// <summary>The subscription expired.</summary>
    SubscriptionExpired,

    /// <summary>The store revoked the subscription.</summary>
    SubscriptionRevoked,

    /// <summary>The price of the subscription changed.</summary>
    SubscriptionPriceChange,

    /// <summary>The renewal date was extended.</summary>
    SubscriptionRenewalExtended,

    /// <summary>The user redeemed an offer.</summary>
    SubscriptionOfferRedeemed,

    /// <summary>A one-time purchase completed.</summary>
    PurchaseCompleted,

    /// <summary>A purchase was refunded.</summary>
    Refunded,

    /// <summary>The store declined a refund request.</summary>
    RefundDeclined,

    /// <summary>A refund was reversed.</summary>
    RefundReversed,

    /// <summary>The store asks for consumption data.</summary>
    ConsumptionRequest,

    /// <summary>Metadata of the purchase changed.</summary>
    MetadataUpdate,

    /// <summary>The purchase migrated.</summary>
    Migration,

    /// <summary>The user withdrew consent.</summary>
    ConsentRevoked,

    /// <summary>An external purchase token notification.</summary>
    ExternalPurchaseToken,

    /// <summary>The seats of an organization purchase changed.</summary>
    SeatsChanged,
}
