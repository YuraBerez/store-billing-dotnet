using System.Text;

namespace StoreBilling.GooglePlay;

/// <summary>
/// A Real-time Developer Notification: the decoded <c>data</c> of a Pub/Sub message. Exactly one
/// notification block is set. Notification types stay numbers, so a new Google value never fails
/// deserialization.
/// </summary>
public sealed record DeveloperNotification
{
    /// <summary>The version of the notification.</summary>
    public string? Version { get; init; }

    /// <summary>The package name of the app.</summary>
    public string? PackageName { get; init; }

    /// <summary>The time of the event, in milliseconds since the Unix epoch. Google sends a string or a number.</summary>
    public long? EventTimeMillis { get; init; }

    /// <summary>Set for a subscription event.</summary>
    public SubscriptionNotification? SubscriptionNotification { get; init; }

    /// <summary>Set for a one-time purchase event.</summary>
    public OneTimeProductNotification? OneTimeProductNotification { get; init; }

    /// <summary>Set when a purchase was voided (refunded, canceled or charged back).</summary>
    public VoidedPurchaseNotification? VoidedPurchaseNotification { get; init; }

    /// <summary>Set when Google asks the developer to review a refund request.</summary>
    public PendingRefundReviewNotification? PendingRefundReviewNotification { get; init; }

    /// <summary>Set for a test notification from Play Console.</summary>
    public TestNotification? TestNotification { get; init; }
}

/// <summary>A subscription event. <see cref="object.ToString"/> does not show the purchase token.</summary>
public sealed record SubscriptionNotification
{
    /// <summary>The version of the notification.</summary>
    public string? Version { get; init; }

    /// <summary>The event type, for example 4 (purchased) or 13 (expired).</summary>
    public int? NotificationType { get; init; }

    /// <summary>The purchase token of the subscription.</summary>
    public string? PurchaseToken { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Version = ").Append(Version)
            .Append(", NotificationType = ").Append(NotificationType)
            .Append(", PurchaseToken = ***");
        return true;
    }
}

/// <summary>A one-time purchase event. <see cref="object.ToString"/> does not show the purchase token.</summary>
public sealed record OneTimeProductNotification
{
    /// <summary>The version of the notification.</summary>
    public string? Version { get; init; }

    /// <summary>The event type: 1 purchased, 2 canceled.</summary>
    public int? NotificationType { get; init; }

    /// <summary>The purchase token.</summary>
    public string? PurchaseToken { get; init; }

    /// <summary>The product ID.</summary>
    public string? Sku { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Version = ").Append(Version)
            .Append(", NotificationType = ").Append(NotificationType)
            .Append(", Sku = ").Append(Sku)
            .Append(", PurchaseToken = ***");
        return true;
    }
}

/// <summary>A voided purchase event. <see cref="object.ToString"/> does not show the purchase token.</summary>
public sealed record VoidedPurchaseNotification
{
    /// <summary>The purchase token of the voided purchase.</summary>
    public string? PurchaseToken { get; init; }

    /// <summary>The order ID of the voided order.</summary>
    public string? OrderId { get; init; }

    /// <summary>The product type: 1 subscription, 2 one-time product.</summary>
    public int? ProductType { get; init; }

    /// <summary>The refund type: 1 full refund, 2 quantity-based partial refund.</summary>
    public int? RefundType { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("OrderId = ").Append(OrderId)
            .Append(", ProductType = ").Append(ProductType)
            .Append(", RefundType = ").Append(RefundType)
            .Append(", PurchaseToken = ***");
        return true;
    }
}

/// <summary>
/// A request to review a refund, for example a chargeback. It has no purchase token.
/// <see cref="object.ToString"/> does not show the refund token or the account identifiers.
/// </summary>
public sealed record PendingRefundReviewNotification
{
    /// <summary>The version of the notification.</summary>
    public string? Version { get; init; }

    /// <summary>The token of the pending refund.</summary>
    public string? PendingRefundToken { get; init; }

    /// <summary>The order ID of the order to refund.</summary>
    public string? OrderId { get; init; }

    /// <summary>The reason of the refund request, for example 7 (chargeback).</summary>
    public int? RefundReason { get; init; }

    /// <summary>The obfuscated account ID that the app set on the purchase.</summary>
    public string? ObfuscatedAccountId { get; init; }

    /// <summary>The obfuscated profile ID that the app set on the purchase.</summary>
    public string? ObfuscatedProfileId { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Version = ").Append(Version)
            .Append(", OrderId = ").Append(OrderId)
            .Append(", RefundReason = ").Append(RefundReason)
            .Append(", PendingRefundToken = ***, ObfuscatedAccountId = ***, ObfuscatedProfileId = ***");
        return true;
    }
}

/// <summary>A test notification from Play Console.</summary>
public sealed record TestNotification
{
    /// <summary>The version of the notification.</summary>
    public string? Version { get; init; }
}
