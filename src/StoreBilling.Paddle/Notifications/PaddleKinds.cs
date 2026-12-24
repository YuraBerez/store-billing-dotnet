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
            "subscription.trialing" => NotificationKind.SubscriptionPurchased,
            // Paddle also sends activated when a trial ends and the customer is billed: that is not a second
            // start (the trialing event was the start). The first transaction of that bill is Renewed.
            "subscription.activated" => data.HasTrial ? NotificationKind.SubscriptionUpdated : NotificationKind.SubscriptionPurchased,
            "subscription.imported" => NotificationKind.Migration,
            // Paddle sends no previous values, so a pending scheduled change repeats on every later update:
            // that is a level, not an edge. The kind stays "changed, read the state"; the level is on the
            // notification (ScheduledChangeAction).
            "subscription.updated" => NotificationKind.SubscriptionUpdated,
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

        return data.Origin switch
        {
            "subscription_recurring" => NotificationKind.SubscriptionRenewed,
            // A one-off paid charge on a subscription is a purchase.
            "subscription_charge" => NotificationKind.PurchaseCompleted,
            // The first payment is reported by subscription.activated or trialing (no double start); a
            // proration payment of a plan change is reported by subscription.updated.
            _ => NotificationKind.Unknown,
        };
    }

    private static NotificationKind Adjustment(PaddleEventData data) => (data.Action, data.Status) switch
    {
        // A partial refund keeps the state: only a full refund is Refunded.
        ("refund", "approved") => data.AdjustmentType == "full" ? NotificationKind.Refunded : NotificationKind.Unknown,
        ("refund", "rejected") => NotificationKind.RefundDeclined,
        // Paddle refunds the disputed amount of a chargeback: the same full/partial rule as a refund.
        ("chargeback", "approved") => data.AdjustmentType == "full" ? NotificationKind.Refunded : NotificationKind.Unknown,
        // An early warning: the disputed amount is refunded, a dispute may follow or be reversed.
        ("chargeback_warning", "approved") => NotificationKind.RefundReviewRequested,
        // The reversal adjustment carries the news; the original (status reversed) stays Unknown, so a
        // reversal is not reported twice.
        ("chargeback_reverse" or "chargeback_warning_reverse", "approved") => NotificationKind.RefundReversed,
        _ => NotificationKind.Unknown,
    };
}
