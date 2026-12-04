using System.Text;

namespace StoreBilling.GooglePlay;

/// <summary>
/// A Real-time Developer Notification. <see cref="StoreNotification.NotificationId"/> is the Pub/Sub
/// <c>messageId</c> and <see cref="StoreNotification.SentAt"/> is the event time.
/// <see cref="object.ToString"/> does not show the purchase token, and shows only the status of the
/// snapshots (the subscription ID of a Google Play snapshot is the purchase token).
/// </summary>
public sealed record GooglePlayNotification : StoreNotification
{
    /// <summary>The package name of the app.</summary>
    public required string PackageName { get; init; }

    /// <summary>The purchase token of the notification, if the block has one.</summary>
    public string? PurchaseToken { get; init; }

    /// <summary>The product ID: the <c>sku</c> of a one-time product notification, else the first product ID of the resolved snapshot.</summary>
    public string? ProductId { get; init; }

    /// <summary>The decoded notification.</summary>
    public required DeveloperNotification Payload { get; init; }

    /// <summary>The time Pub/Sub published the message.</summary>
    public DateTimeOffset? PublishTime { get; init; }

    /// <summary>
    /// The current state of the subscription, when <see cref="GooglePlayOptions.ResolveState"/> is
    /// <see langword="true"/> and the notification is about a subscription. When Google reports the
    /// subscription as expired, a revoke notification sets <see cref="SubscriptionStatus.Revoked"/> and a
    /// voided full refund sets <see cref="SubscriptionStatus.Refunded"/>. A refund of one order of a
    /// subscription that is still live keeps the live status.
    /// </summary>
    public SubscriptionSnapshot? Subscription { get; init; }

    /// <summary>
    /// The current state of the one-time purchase, when <see cref="GooglePlayOptions.ResolveState"/>
    /// is <see langword="true"/> and the notification is about a one-time purchase.
    /// </summary>
    public PurchaseSnapshot? Purchase { get; init; }

    /// <inheritdoc />
    protected override bool PrintMembers(StringBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        base.PrintMembers(builder);
        builder.Append(", PackageName = ").Append(PackageName)
            .Append(", PurchaseToken = ").Append(PurchaseToken is null ? "null" : "***")
            .Append(", ProductId = ").Append(ProductId)
            .Append(", PublishTime = ").Append(PublishTime)
            .Append(", Subscription = ").Append(Subscription is null ? "null" : Subscription.Status.ToString())
            .Append(", Purchase = ").Append(Purchase is null ? "null" : Purchase.State.ToString());
        return true;
    }
}
