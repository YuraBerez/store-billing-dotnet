namespace StoreBilling.AppStore;

/// <summary>
/// A verified App Store Server Notification V2. The signed transaction and renewal info inside it
/// are verified too.
/// </summary>
public sealed record AppStoreNotification : StoreNotification
{
    /// <summary>The verified notification payload.</summary>
    public required NotificationPayload Payload { get; init; }

    /// <summary>The verified signed transaction in the <c>data</c> block, if any.</summary>
    public JwsTransaction? Transaction { get; init; }

    /// <summary>The verified signed renewal info in the <c>data</c> block, if any.</summary>
    public JwsRenewalInfo? RenewalInfo { get; init; }

    /// <summary>The subscription mapped from <see cref="Transaction"/> when it is an auto-renewable subscription.</summary>
    public SubscriptionSnapshot? Subscription { get; init; }

    /// <summary>The purchase mapped from <see cref="Transaction"/> when it is not an auto-renewable subscription.</summary>
    public PurchaseSnapshot? Purchase { get; init; }
}
