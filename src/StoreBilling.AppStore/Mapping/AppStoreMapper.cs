namespace StoreBilling.AppStore;

/// <summary>
/// Maps verified App Store data to the store-neutral model. Pure functions without I/O. Unknown
/// Apple values map to an <c>Unknown</c> member; the raw values stay on the raw models.
/// </summary>
public static class AppStoreMapper
{
    private const string AutoRenewableSubscription = "Auto-Renewable Subscription";
    private const string FamilyRevoke = "FAMILY_REVOKE";
    private const string Purchased = "PURCHASED";

    /// <summary>Maps a verified subscription transaction and its renewal info to a snapshot.</summary>
    /// <param name="transaction">The verified latest transaction of the subscription.</param>
    /// <param name="renewalInfo">The verified renewal info with the same original transaction ID, if any.</param>
    /// <param name="status">The Apple subscription status (1 to 5), if known.</param>
    /// <returns>The snapshot.</returns>
    /// <exception cref="SignatureVerificationException">
    /// The transaction has no valid environment, original transaction ID or product ID, or a date is
    /// out of range (<see cref="VerificationFailure.MalformedData"/>).
    /// </exception>
    public static SubscriptionSnapshot ToSubscriptionSnapshot(JwsTransaction transaction, JwsRenewalInfo? renewalInfo, int? status)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return new SubscriptionSnapshot
        {
            Store = Store.AppStore,
            Environment = RequireEnvironment(transaction.Environment),
            SubscriptionId = Require(transaction.OriginalTransactionId, "originalTransactionId"),
            LatestTransactionId = transaction.TransactionId,
            ProductIds = [Require(transaction.ProductId, "productId")],
            LineItems = [new LineItem { ProductId = transaction.ProductId!, OfferId = transaction.OfferIdentifier }],
            Status = ToSubscriptionStatus(status, transaction),
            StartedAt = ToDate(transaction.OriginalPurchaseDate),
            ExpiresAt = ToDate(transaction.ExpiresDate),
            GracePeriodEndsAt = ToDate(renewalInfo?.GracePeriodExpiresDate),
            AutoRenews = renewalInfo?.AutoRenewStatus == 1,
            RenewalProductId = renewalInfo?.AutoRenewProductId,
            AccountToken = transaction.AppAccountToken,
            OfferType = ToOfferType(transaction.OfferType),
            IsFreeTrial = string.Equals(transaction.OfferDiscountType, "FREE_TRIAL", StringComparison.Ordinal),
            Price = ToPrice(transaction.Price),
            Currency = transaction.Currency,
            Ownership = ToOwnership(transaction.InAppOwnershipType),
            RevocationReason = ToRevocationReason(transaction.RevocationReason, transaction.RevocationDate),
        };
    }

    /// <summary>Maps a verified one-time purchase transaction to a snapshot.</summary>
    /// <param name="transaction">The verified transaction.</param>
    /// <returns>The snapshot with one line item.</returns>
    /// <exception cref="SignatureVerificationException">
    /// The transaction has no valid environment or product ID, or a date is out of range
    /// (<see cref="VerificationFailure.MalformedData"/>).
    /// </exception>
    public static PurchaseSnapshot ToPurchaseSnapshot(JwsTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var state = transaction.RevocationDate is null
            ? PurchaseState.Purchased
            : transaction.RevocationType == FamilyRevoke ? PurchaseState.Canceled : PurchaseState.Refunded;
        return new PurchaseSnapshot
        {
            Store = Store.AppStore,
            Environment = RequireEnvironment(transaction.Environment),
            TransactionId = transaction.TransactionId,
            LineItems = [new LineItem { ProductId = Require(transaction.ProductId, "productId"), Quantity = transaction.Quantity ?? 1 }],
            State = state,
            PurchasedAt = ToDate(transaction.PurchaseDate),
            AccountToken = transaction.AppAccountToken,
            Ownership = ToOwnership(transaction.InAppOwnershipType),
        };
    }

    /// <summary>Maps an Apple notification type and subtype to a store-neutral kind.</summary>
    /// <param name="notificationType">The Apple <c>notificationType</c>.</param>
    /// <param name="subtype">The Apple <c>subtype</c>, if any.</param>
    /// <returns>The kind, or <see cref="NotificationKind.Unknown"/> for a value this version does not know.</returns>
    public static NotificationKind ToNotificationKind(string notificationType, string? subtype) => notificationType switch
    {
        "SUBSCRIBED" => NotificationKind.SubscriptionPurchased,
        "DID_RENEW" => subtype == "BILLING_RECOVERY" ? NotificationKind.SubscriptionRecovered : NotificationKind.SubscriptionRenewed,
        "DID_CHANGE_RENEWAL_STATUS" => subtype switch
        {
            "AUTO_RENEW_DISABLED" => NotificationKind.SubscriptionRenewalDisabled,
            "AUTO_RENEW_ENABLED" => NotificationKind.SubscriptionRenewalEnabled,
            _ => NotificationKind.Unknown,
        },
        "DID_CHANGE_RENEWAL_PREF" => NotificationKind.SubscriptionPlanChanged,
        "DID_FAIL_TO_RENEW" => subtype == "GRACE_PERIOD" ? NotificationKind.SubscriptionInGracePeriod : NotificationKind.SubscriptionRenewalFailed,
        "GRACE_PERIOD_EXPIRED" => NotificationKind.SubscriptionGracePeriodExpired,
        "EXPIRED" => NotificationKind.SubscriptionExpired,
        "REVOKE" => NotificationKind.SubscriptionRevoked,
        "PRICE_INCREASE" or "PRICE_CHANGE" => NotificationKind.SubscriptionPriceChange,
        "RENEWAL_EXTENDED" or "RENEWAL_EXTENSION" => NotificationKind.SubscriptionRenewalExtended,
        "OFFER_REDEEMED" => NotificationKind.SubscriptionOfferRedeemed,
        "ONE_TIME_CHARGE" => NotificationKind.PurchaseCompleted,
        "REFUND" => NotificationKind.Refunded,
        "REFUND_DECLINED" => NotificationKind.RefundDeclined,
        "REFUND_REVERSED" => NotificationKind.RefundReversed,
        "CONSUMPTION_REQUEST" => NotificationKind.ConsumptionRequest,
        "METADATA_UPDATE" => NotificationKind.MetadataUpdate,
        "MIGRATION" => NotificationKind.Migration,
        "RESCIND_CONSENT" => NotificationKind.ConsentRevoked,
        "EXTERNAL_PURCHASE_TOKEN" => NotificationKind.ExternalPurchaseToken,
        "UNCLAIM_SEATS" => NotificationKind.SeatsChanged,
        "TEST" => NotificationKind.Test,
        _ => NotificationKind.Unknown,
    };

    /// <summary>Maps an Apple <c>environment</c> value.</summary>
    /// <param name="environment">The raw value.</param>
    /// <returns>The environment, or <see langword="null"/> for a missing or unknown value.</returns>
    public static StoreEnvironment? ToEnvironment(string? environment) => environment switch
    {
        "Production" => StoreEnvironment.Production,
        "Sandbox" => StoreEnvironment.Sandbox,
        _ => null,
    };

    internal static bool IsAutoRenewable(JwsTransaction transaction) =>
        transaction.Type == AutoRenewableSubscription;

    internal static SubscriptionStatus ToSubscriptionStatus(int? status, JwsTransaction transaction) => status switch
    {
        1 => SubscriptionStatus.Active,
        2 => SubscriptionStatus.Expired,
        3 => SubscriptionStatus.OnHold,
        4 => SubscriptionStatus.GracePeriod,
        5 => ToRevokedStatus(transaction),
        _ => SubscriptionStatus.Unknown,
    };

    internal static OfferType ToOfferType(int? offerType) => offerType switch
    {
        null => OfferType.None,
        1 => OfferType.Introductory,
        2 => OfferType.Promotional,
        3 => OfferType.OfferCode,
        4 => OfferType.WinBack,
        5 => OfferType.Retention,
        _ => OfferType.Unknown,
    };

    internal static Ownership ToOwnership(string? ownership) => ownership switch
    {
        Purchased => Ownership.Purchased,
        "FAMILY_SHARED" => Ownership.FamilyShared,
        "ASSIGNED" => Ownership.Assigned,
        _ => Ownership.Unknown,
    };

    internal static RevocationReason ToRevocationReason(int? reason, long? revocationDate) => reason switch
    {
        null => revocationDate is null ? RevocationReason.None : RevocationReason.Unknown,
        0 => RevocationReason.Other,
        1 => RevocationReason.AppIssue,
        _ => RevocationReason.Unknown,
    };

    private static SubscriptionStatus ToRevokedStatus(JwsTransaction transaction) => transaction.RevocationType switch
    {
        "REFUND_FULL" or "REFUND_PRORATED" => SubscriptionStatus.Refunded,
        FamilyRevoke => SubscriptionStatus.Revoked,

        // No revocationType (older data): a refund has a revocation date and reason and the
        // purchaser owns the subscription; everything else is a revocation.
        null when transaction.RevocationDate is not null
            && transaction.RevocationReason is not null
            && transaction.InAppOwnershipType == Purchased => SubscriptionStatus.Refunded,
        _ => SubscriptionStatus.Revoked,
    };

    private static decimal? ToPrice(long? milliunits) => milliunits is null ? null : milliunits.Value / 1000m;

    private static DateTimeOffset? ToDate(long? milliseconds)
    {
        if (milliseconds is null)
        {
            return null;
        }

        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds.Value);
        }
        catch (ArgumentOutOfRangeException e)
        {
            throw new SignatureVerificationException(VerificationFailure.MalformedData, "A date in the App Store data is out of range.", e);
        }
    }

    private static StoreEnvironment RequireEnvironment(string? environment) =>
        ToEnvironment(environment)
        ?? throw new SignatureVerificationException(VerificationFailure.MalformedData, "The App Store data has no valid environment.");

    private static string Require(string? value, string field) =>
        string.IsNullOrEmpty(value)
            ? throw new SignatureVerificationException(VerificationFailure.MalformedData, $"The App Store data has no {field}.")
            : value;
}
