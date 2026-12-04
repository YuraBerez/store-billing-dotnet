namespace StoreBilling.Stripe;

/// <summary>Maps a Stripe event type (and a few stable payload keys) to a <see cref="NotificationKind"/>.</summary>
internal static class StripeKinds
{
    public static NotificationKind Of(StripeEvent stripeEvent)
    {
        var data = stripeEvent.DataObject;
        return stripeEvent.Type switch
        {
            "customer.subscription.created" => NotificationKind.SubscriptionPurchased,
            "customer.subscription.updated" => Updated(data, stripeEvent.PreviousAttributes),
            "customer.subscription.deleted" => NotificationKind.SubscriptionExpired,
            "customer.subscription.paused" => NotificationKind.SubscriptionPaused,
            "customer.subscription.resumed" => NotificationKind.SubscriptionRecovered,
            "customer.subscription.trial_will_end" => NotificationKind.SubscriptionUpdated,
            "invoice.paid" => data.BillingReason == "subscription_create"
                ? NotificationKind.SubscriptionPurchased
                : NotificationKind.SubscriptionRenewed,
            "invoice.payment_failed" or "invoice.payment_action_required" => NotificationKind.SubscriptionRenewalFailed,
            // A delayed payment method (bank debit, bank transfer) completes the session unpaid; the
            // money arrives with async_payment_succeeded, or async_payment_failed says it did not.
            "checkout.session.completed" => data.PaymentStatus is "paid" or "no_payment_required"
                ? Purchased(data.Mode)
                : NotificationKind.Unknown,
            "checkout.session.async_payment_succeeded" => Purchased(data.Mode),
            "checkout.session.async_payment_failed" => data.Mode switch
            {
                "subscription" => NotificationKind.SubscriptionRenewalFailed,
                "payment" => NotificationKind.PurchaseCanceled,
                _ => NotificationKind.Unknown,
            },
            "payment_intent.succeeded" => NotificationKind.PurchaseCompleted,
            "payment_intent.payment_failed" or "payment_intent.canceled" => NotificationKind.PurchaseCanceled,
            "charge.refunded" => NotificationKind.Refunded,
            "refund.failed" => NotificationKind.RefundReversed,
            "charge.dispute.created" => NotificationKind.RefundReviewRequested,
            "charge.dispute.closed" => data.Status switch
            {
                "lost" => NotificationKind.Refunded,
                "won" or "warning_closed" => NotificationKind.RefundDeclined,
                _ => NotificationKind.Unknown,
            },
            _ => NotificationKind.Unknown,
        };
    }

    private static NotificationKind Purchased(string? mode) => mode switch
    {
        "subscription" => NotificationKind.SubscriptionPurchased,
        "payment" => NotificationKind.PurchaseCompleted,
        _ => NotificationKind.Unknown,
    };

    /// <summary>
    /// The kind of <c>customer.subscription.updated</c> from the old values in <c>previous_attributes</c>
    /// and the new values of the same keys. Both come from one event, so the event order cannot make
    /// them disagree.
    /// </summary>
    private static NotificationKind Updated(StripeEventObject data, StripePreviousAttributes? previous)
    {
        if (previous is null)
        {
            return NotificationKind.SubscriptionUpdated;
        }

        var keys = previous.Keys;
        if (keys.Contains("status"))
        {
            var kind = (previous.Status, data.Status) switch
            {
                ("past_due" or "unpaid", "active") => NotificationKind.SubscriptionRecovered,
                (not "past_due", "past_due") => NotificationKind.SubscriptionRenewalFailed,
                (not "unpaid", "unpaid") => NotificationKind.SubscriptionOnHold,
                _ => NotificationKind.Unknown,
            };
            if (kind != NotificationKind.Unknown)
            {
                return kind;
            }
        }

        if (keys.Contains("cancel_at_period_end") || keys.Contains("cancel_at"))
        {
            return data.CancelAtPeriodEnd == true || data.CancelAt is not null
                ? NotificationKind.SubscriptionRenewalDisabled
                : NotificationKind.SubscriptionRenewalEnabled;
        }

        return previous.PlanChanged ? NotificationKind.SubscriptionPlanChanged : NotificationKind.SubscriptionUpdated;
    }
}
