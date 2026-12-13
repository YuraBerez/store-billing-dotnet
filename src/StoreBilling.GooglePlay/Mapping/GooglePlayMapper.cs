using System.Globalization;
using StoreBilling.GooglePlay.Serialization;

namespace StoreBilling.GooglePlay;

/// <summary>
/// Maps Google Play Developer API resources and Real-time Developer Notifications to the
/// store-neutral model. Pure functions: no I/O, no clock.
/// </summary>
public static class GooglePlayMapper
{
    private const string Acknowledged = "ACKNOWLEDGEMENT_STATE_ACKNOWLEDGED";
    private const string TransitionScheduled = "SCHEDULED";

    /// <summary>
    /// Maps a subscription purchase. A revoked or refunded subscription has the Google state
    /// <c>SUBSCRIPTION_STATE_EXPIRED</c>, so this method returns <see cref="SubscriptionStatus.Expired"/>
    /// and <see cref="RevocationReason.None"/> for it; only a notification tells a revoke or a refund.
    /// </summary>
    /// <param name="purchaseToken">The purchase token. It becomes <see cref="SubscriptionSnapshot.SubscriptionId"/>.</param>
    /// <param name="subscription">The subscription from <c>purchases.subscriptionsv2.get</c>.</param>
    /// <returns>The snapshot.</returns>
    /// <exception cref="StoreApiException">A time or money value in the resource is not valid (non-transient).</exception>
    public static SubscriptionSnapshot ToSubscriptionSnapshot(string purchaseToken, SubscriptionPurchaseV2 subscription)
    {
        ArgumentException.ThrowIfNullOrEmpty(purchaseToken);
        ArgumentNullException.ThrowIfNull(subscription);

        var items = (subscription.LineItems ?? []).Where(i => i is not null).ToList();
        var expiries = items.Select(i => GoogleTime.Parse(i.ExpiryTime)).ToList();
        SubscriptionPurchaseLineItem? latest = null;
        DateTimeOffset? expiresAt = null;
        for (var i = 0; i < items.Count; i++)
        {
            if (latest is null || (expiries[i] is { } expiry && (expiresAt is null || expiry > expiresAt)))
            {
                latest = items[i];
                expiresAt = expiries[i] ?? expiresAt;
            }
        }

        var status = ToSubscriptionStatus(subscription.SubscriptionState);
        var plan = latest?.AutoRenewingPlan;
        return new SubscriptionSnapshot
        {
            Store = Store.GooglePlay,
            Environment = subscription.TestPurchase.HasValue ? StoreEnvironment.Sandbox : StoreEnvironment.Production,
            SubscriptionId = purchaseToken,
            ProductIds = items.Select(i => i.ProductId).OfType<string>().Distinct(StringComparer.Ordinal).ToList(),
            LineItems = items
                .Select((item, index) => (Item: item, ExpiresAt: expiries[index]))
                .Where(i => i.Item.ProductId is not null)
                .Select(i => new LineItem
                {
                    ProductId = i.Item.ProductId!,
                    PlanId = i.Item.OfferDetails?.BasePlanId,
                    OfferId = i.Item.OfferDetails?.OfferId,
                    ExpiresAt = i.ExpiresAt,
                })
                .ToList(),
            Status = status,
            ExpiresAt = expiresAt,
            GracePeriodEndsAt = status == SubscriptionStatus.GracePeriod ? expiresAt : null,
            StartedAt = GoogleTime.Parse(subscription.StartTime),
            LatestTransactionId = latest?.LatestSuccessfulOrderId ?? subscription.LatestOrderId,
            LinkedPurchaseToken = subscription.LinkedPurchaseToken,
            AutoRenews = items.Any(i => i.AutoRenewingPlan?.AutoRenewEnabled == true),
            RenewalProductId = RenewalProductId(items),
            OfferType = latest is null ? OfferType.None : ToOfferType(latest),
            IsFreeTrial = latest?.OfferPhase?.FreeTrial is not null,
            Price = GoogleMoney.ToDecimal(plan?.RecurringPrice),
            Currency = plan?.RecurringPrice?.CurrencyCode,
            AccountToken = subscription.ExternalAccountIdentifiers?.ObfuscatedExternalAccountId,
            Ownership = Ownership.Purchased,
            IsAcknowledged = string.Equals(subscription.AcknowledgementState, Acknowledged, StringComparison.Ordinal),
            RevocationReason = RevocationReason.None,
        };
    }

    /// <summary>
    /// Maps a one-time product purchase. A <c>PURCHASED</c> purchase is <see cref="PurchaseState.Refunded"/>
    /// when no item has a refundable quantity left.
    /// </summary>
    /// <param name="purchaseToken">The purchase token.</param>
    /// <param name="purchase">The purchase from <c>purchases.productsv2.getproductpurchasev2</c>.</param>
    /// <returns>The snapshot.</returns>
    /// <exception cref="StoreApiException">A time value in the resource is not valid (non-transient).</exception>
    public static PurchaseSnapshot ToPurchaseSnapshot(string purchaseToken, ProductPurchaseV2 purchase)
    {
        ArgumentException.ThrowIfNullOrEmpty(purchaseToken);
        ArgumentNullException.ThrowIfNull(purchase);

        var items = (purchase.ProductLineItem ?? []).Where(i => i?.ProductId is not null).ToList();
        return new PurchaseSnapshot
        {
            Store = Store.GooglePlay,
            Environment = purchase.TestPurchaseContext.HasValue ? StoreEnvironment.Sandbox : StoreEnvironment.Production,
            TransactionId = purchase.OrderId,
            PurchaseToken = purchaseToken,
            LineItems = items
                .Select(i => new LineItem
                {
                    ProductId = i.ProductId!,
                    Quantity = i.ProductOfferDetails?.Quantity ?? 1,
                    PurchaseOptionId = i.ProductOfferDetails?.PurchaseOptionId,
                    PlanId = i.ProductOfferDetails?.PurchaseOptionId,
                    OfferId = i.ProductOfferDetails?.OfferId,
                })
                .ToList(),
            State = ToPurchaseState(purchase.PurchaseStateContext?.PurchaseState, items),
            PurchasedAt = GoogleTime.Parse(purchase.PurchaseCompletionTime),
            AccountToken = purchase.ObfuscatedExternalAccountId,
            Ownership = Ownership.Purchased,
            IsAcknowledged = string.Equals(purchase.AcknowledgementState, Acknowledged, StringComparison.Ordinal),
        };
    }

    /// <summary>Maps a Google <c>subscriptionState</c>. <c>SUBSCRIPTION_STATE_CANCELED</c> is <see cref="SubscriptionStatus.Active"/> (it has not expired yet).</summary>
    /// <param name="subscriptionState">The Google value, for example <c>SUBSCRIPTION_STATE_ACTIVE</c>.</param>
    /// <returns>The status; <see cref="SubscriptionStatus.Unknown"/> for a missing or new value.</returns>
    public static SubscriptionStatus ToSubscriptionStatus(string? subscriptionState) => subscriptionState switch
    {
        "SUBSCRIPTION_STATE_PENDING" => SubscriptionStatus.Pending,
        "SUBSCRIPTION_STATE_ACTIVE" => SubscriptionStatus.Active,
        "SUBSCRIPTION_STATE_CANCELED" => SubscriptionStatus.Active,
        "SUBSCRIPTION_STATE_IN_GRACE_PERIOD" => SubscriptionStatus.GracePeriod,
        "SUBSCRIPTION_STATE_ON_HOLD" => SubscriptionStatus.OnHold,
        "SUBSCRIPTION_STATE_PAUSED" => SubscriptionStatus.Paused,
        "SUBSCRIPTION_STATE_EXPIRED" => SubscriptionStatus.Expired,
        "SUBSCRIPTION_STATE_PENDING_PURCHASE_CANCELED" => SubscriptionStatus.Expired,
        _ => SubscriptionStatus.Unknown,
    };

    /// <summary>Maps a Real-time Developer Notification to its kind. A new code or block is <see cref="NotificationKind.Unknown"/>.</summary>
    /// <param name="notification">The notification.</param>
    /// <returns>The kind.</returns>
    public static NotificationKind ToNotificationKind(DeveloperNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (notification.SubscriptionNotification is { } subscription)
        {
            return ToSubscriptionKind(subscription.NotificationType);
        }

        if (notification.OneTimeProductNotification is { } oneTime)
        {
            return oneTime.NotificationType switch
            {
                1 => NotificationKind.PurchaseCompleted,
                2 => NotificationKind.PurchaseCanceled,
                _ => NotificationKind.Unknown,
            };
        }

        if (notification.VoidedPurchaseNotification is not null)
        {
            return NotificationKind.Refunded;
        }

        if (notification.PendingRefundReviewNotification is not null)
        {
            return NotificationKind.RefundReviewRequested;
        }

        return notification.TestNotification is not null ? NotificationKind.Test : NotificationKind.Unknown;
    }

    /// <summary>The block name (<see cref="StoreNotification.RawType"/>) and its code (<see cref="StoreNotification.RawSubtype"/>).</summary>
    internal static (string RawType, string? RawSubtype) ToRawType(DeveloperNotification notification)
    {
        static string? Code(int? value) => value?.ToString(CultureInfo.InvariantCulture);

        if (notification.SubscriptionNotification is { } subscription)
        {
            return ("subscriptionNotification", Code(subscription.NotificationType));
        }

        if (notification.OneTimeProductNotification is { } oneTime)
        {
            return ("oneTimeProductNotification", Code(oneTime.NotificationType));
        }

        if (notification.VoidedPurchaseNotification is { } voided)
        {
            return ("voidedPurchaseNotification", Code(voided.RefundType));
        }

        if (notification.PendingRefundReviewNotification is not null)
        {
            return ("pendingRefundReviewNotification", null);
        }

        return notification.TestNotification is not null ? ("testNotification", null) : ("unknown", null);
    }

    /// <summary>The revocation reason for a revoked or refunded subscription, from its canceled-state context.</summary>
    internal static RevocationReason ToRevocationReason(SubscriptionPurchaseV2 subscription) =>
        subscription.CanceledStateContext is { } context
            && (context.DeveloperInitiatedCancellation.HasValue || context.SystemInitiatedCancellation.HasValue)
            ? RevocationReason.Other
            : RevocationReason.Unknown;

    private static NotificationKind ToSubscriptionKind(int? type) => type switch
    {
        1 => NotificationKind.SubscriptionRecovered,
        2 => NotificationKind.SubscriptionRenewed,
        3 => NotificationKind.SubscriptionRenewalDisabled,
        4 => NotificationKind.SubscriptionPurchased,
        5 => NotificationKind.SubscriptionOnHold,
        6 => NotificationKind.SubscriptionInGracePeriod,
        7 => NotificationKind.SubscriptionRenewalEnabled,
        8 or 19 or 22 => NotificationKind.SubscriptionPriceChange,
        9 => NotificationKind.SubscriptionRenewalExtended,
        10 => NotificationKind.SubscriptionPaused,
        11 => NotificationKind.SubscriptionPauseScheduleChanged,
        12 => NotificationKind.SubscriptionRevoked,
        13 => NotificationKind.SubscriptionExpired,
        17 or 21 => NotificationKind.SubscriptionPlanChanged,
        18 => NotificationKind.SubscriptionRenewalDisabled,
        20 => NotificationKind.SubscriptionPendingPurchaseCanceled,
        _ => NotificationKind.Unknown,
    };

    private static string? RenewalProductId(List<SubscriptionPurchaseLineItem> items)
    {
        var scheduled = items
            .Select(i => i.AutoRenewingPlan?.PlanTransitionDetails)
            .FirstOrDefault(t => t?.ProductId is not null
                && string.Equals(t.TransitionInfo?.TransitionState, TransitionScheduled, StringComparison.Ordinal));
        return scheduled?.ProductId
            ?? items.Select(i => i.DeferredItemReplacement?.ProductId).FirstOrDefault(p => p is not null);
    }

    private static OfferType ToOfferType(SubscriptionPurchaseLineItem item)
    {
        if (item.SignupPromotion is not null)
        {
            return OfferType.OfferCode;
        }

        return item.OfferPhase switch
        {
            null => OfferType.None,
            { FreeTrial: not null } or { IntroductoryPrice: not null } => OfferType.Introductory,
            { BasePrice: not null } or { ProrationPeriod: not null } => OfferType.None,
            _ => OfferType.Unknown,
        };
    }

    private static PurchaseState ToPurchaseState(string? state, List<ProductLineItem> items) => state switch
    {
        "PENDING" => PurchaseState.Pending,
        "CANCELLED" => PurchaseState.Canceled,
        "PURCHASED" when items.Count > 0 && items.All(IsFullyRefunded) => PurchaseState.Refunded,
        "PURCHASED" => PurchaseState.Purchased,
        _ => PurchaseState.Unknown,
    };

    private static bool IsFullyRefunded(ProductLineItem item) =>
        item.ProductOfferDetails is { RefundableQuantity: 0 } details && (details.Quantity ?? 1) > 0;
}
