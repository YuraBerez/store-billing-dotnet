namespace StoreBilling.Paddle;

/// <summary>Maps a Paddle event to a store-neutral kind. See ADR-0011 and the issue design for the table.</summary>
internal static class PaddleKinds
{
    public static NotificationKind Of(PaddleEvent paddleEvent)
    {
        var data = paddleEvent.Data;
        return paddleEvent.EventType switch
        {
            "subscription.created" => NotificationKind.Unknown, // the state can still be unpaid
            "subscription.activated" or "subscription.trialing" => NotificationKind.SubscriptionPurchased,
            "subscription.imported" => NotificationKind.Migration,
            // Paddle sends no previous values: only a scheduled cancel is a certain change.
            "subscription.updated" => data.ScheduledChangeAction == "cancel"
                ? NotificationKind.SubscriptionRenewalDisabled
                : NotificationKind.SubscriptionUpdated,
            // No grace period and no access: OnHold (the host decides its own grace policy).
            "subscription.past_due" => NotificationKind.SubscriptionOnHold,
            "subscription.paused" => NotificationKind.SubscriptionPaused,
            "subscription.resumed" => NotificationKind.SubscriptionRecovered,
            "subscription.canceled" => NotificationKind.SubscriptionExpired,
            "transaction.completed" => Completed(data),
            "transaction.past_due" => data.SubscriptionId is null ? NotificationKind.Unknown : NotificationKind.SubscriptionRenewalFailed,
            "transaction.payment_failed" => data.SubscriptionId is null ? NotificationKind.PurchaseCanceled : NotificationKind.SubscriptionRenewalFailed,
            "transaction.canceled" => NotificationKind.PurchaseCanceled,
            "adjustment.created" or "adjustment.updated" => Adjustment(data),
            _ => NotificationKind.Unknown,
        };
    }

    private static NotificationKind Completed(PaddleEventData data)
    {
        if (data.SubscriptionId is null)
        {
            return NotificationKind.PurchaseCompleted;
        }

        // The first payment of a subscription is reported by subscription.activated (no double start).
        return data.Origin == "subscription_recurring" ? NotificationKind.SubscriptionRenewed : NotificationKind.Unknown;
    }

    private static NotificationKind Adjustment(PaddleEventData data) => (data.Action, data.Status) switch
    {
        // A partial refund keeps the state: only a full refund is Refunded.
        ("refund", "approved") => data.AdjustmentType == "full" ? NotificationKind.Refunded : NotificationKind.Unknown,
        ("refund", "rejected") => NotificationKind.RefundDeclined,
        // Paddle refunds the disputed amount of a chargeback.
        ("chargeback", "approved") => NotificationKind.Refunded,
        // An early warning: the disputed amount is refunded, a dispute may follow or be reversed.
        ("chargeback_warning", "approved") => NotificationKind.RefundReviewRequested,
        // The reversal adjustment carries the news; the original (status reversed) stays Unknown, so a
        // reversal is not reported twice.
        ("chargeback_reverse" or "chargeback_warning_reverse", "approved") => NotificationKind.RefundReversed,
        _ => NotificationKind.Unknown,
    };
}
