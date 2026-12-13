using StoreBilling.AppStore.Tests.TestPki;

namespace StoreBilling.AppStore.Tests.Mapping;

public class AppStoreMapperTests
{
    private static readonly DateTimeOffset Purchase = new(2025, 5, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Subscription_maps_every_field()
    {
        var transaction = Subscription() with { OfferType = 4, OfferIdentifier = "winback_offer", RevocationReason = null };
        var renewal = new JwsRenewalInfo
        {
            OriginalTransactionId = TestPayloads.OriginalTransactionId,
            AutoRenewStatus = 1,
            AutoRenewProductId = "premium_yearly",
            GracePeriodExpiresDate = Purchase.AddDays(40).ToUnixTimeMilliseconds(),
            Environment = "Production",
        };

        var snapshot = AppStoreMapper.ToSubscriptionSnapshot(transaction, renewal, 4);

        Assert.Equal(Store.AppStore, snapshot.Store);
        Assert.Equal(StoreEnvironment.Production, snapshot.Environment);
        Assert.Equal(TestPayloads.OriginalTransactionId, snapshot.SubscriptionId);
        Assert.Equal(TestPayloads.TransactionId, snapshot.LatestTransactionId);
        Assert.Equal([TestPayloads.ProductId], snapshot.ProductIds);
        Assert.Equal([new LineItem { ProductId = TestPayloads.ProductId, OfferId = "winback_offer" }], snapshot.LineItems);
        Assert.Null(snapshot.ObservedAt);
        Assert.Equal(SubscriptionStatus.GracePeriod, snapshot.Status);
        Assert.Equal(Purchase.AddDays(-30), snapshot.StartedAt);
        Assert.Equal(Purchase.AddDays(30), snapshot.ExpiresAt);
        Assert.Equal(Purchase.AddDays(40), snapshot.GracePeriodEndsAt);
        Assert.True(snapshot.AutoRenews);
        Assert.Equal("premium_yearly", snapshot.RenewalProductId);
        Assert.Equal(TestPayloads.AccountToken, snapshot.AccountToken);
        Assert.Equal(OfferType.WinBack, snapshot.OfferType);
        Assert.Equal(4.99m, snapshot.Price);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Equal(Ownership.Purchased, snapshot.Ownership);
        Assert.Equal(RevocationReason.None, snapshot.RevocationReason);
        Assert.True(snapshot.IsAcknowledged);
    }

    [Fact]
    public void Subscription_without_renewal_info_does_not_auto_renew()
    {
        var snapshot = AppStoreMapper.ToSubscriptionSnapshot(Subscription() with { Price = null }, null, null);

        Assert.False(snapshot.AutoRenews);
        Assert.Null(snapshot.RenewalProductId);
        Assert.Null(snapshot.GracePeriodEndsAt);
        Assert.Null(snapshot.Price);
        Assert.Equal(SubscriptionStatus.Unknown, snapshot.Status);
        Assert.Equal([new LineItem { ProductId = TestPayloads.ProductId }], snapshot.LineItems);
    }

    [Theory]
    [InlineData(1, SubscriptionStatus.Active)]
    [InlineData(2, SubscriptionStatus.Expired)]
    [InlineData(3, SubscriptionStatus.OnHold)]
    [InlineData(4, SubscriptionStatus.GracePeriod)]
    [InlineData(6, SubscriptionStatus.Unknown)]
    [InlineData(null, SubscriptionStatus.Unknown)]
    public void Status_maps(int? status, SubscriptionStatus expected)
    {
        Assert.Equal(expected, AppStoreMapper.ToSubscriptionSnapshot(Subscription(), null, status).Status);
    }

    [Theory]
    [InlineData("REFUND_FULL", null, null, "FAMILY_SHARED", SubscriptionStatus.Refunded)]
    [InlineData("REFUND_PRORATED", null, null, "FAMILY_SHARED", SubscriptionStatus.Refunded)]
    [InlineData("FAMILY_REVOKE", 1700000000000L, 0, "PURCHASED", SubscriptionStatus.Revoked)]
    [InlineData("SOMETHING_NEW", 1700000000000L, 0, "PURCHASED", SubscriptionStatus.Revoked)]
    [InlineData(null, 1700000000000L, 1, "PURCHASED", SubscriptionStatus.Refunded)]
    [InlineData(null, 1700000000000L, null, "PURCHASED", SubscriptionStatus.Revoked)]
    [InlineData(null, null, 1, "PURCHASED", SubscriptionStatus.Revoked)]
    [InlineData(null, 1700000000000L, 0, "FAMILY_SHARED", SubscriptionStatus.Revoked)]
    public void Status_5_uses_revocation_type_first(
        string? revocationType, long? revocationDate, int? revocationReason, string ownership, SubscriptionStatus expected)
    {
        var transaction = Subscription() with
        {
            RevocationType = revocationType,
            RevocationDate = revocationDate,
            RevocationReason = revocationReason,
            InAppOwnershipType = ownership,
        };

        Assert.Equal(expected, AppStoreMapper.ToSubscriptionSnapshot(transaction, null, 5).Status);
    }

    [Theory]
    [InlineData(null, OfferType.None)]
    [InlineData(1, OfferType.Introductory)]
    [InlineData(2, OfferType.Promotional)]
    [InlineData(3, OfferType.OfferCode)]
    [InlineData(4, OfferType.WinBack)]
    [InlineData(5, OfferType.Retention)]
    [InlineData(9, OfferType.Unknown)]
    public void Offer_type_maps(int? offerType, OfferType expected)
    {
        Assert.Equal(expected, AppStoreMapper.ToSubscriptionSnapshot(Subscription() with { OfferType = offerType }, null, 1).OfferType);
    }

    [Theory]
    [InlineData("FREE_TRIAL", true)]
    [InlineData("PAY_AS_YOU_GO", false)]
    [InlineData("PAY_UP_FRONT", false)]
    [InlineData(null, false)]
    public void Only_the_free_trial_payment_mode_is_a_free_trial(string? discountType, bool expected)
    {
        var transaction = Subscription() with { OfferType = 1, OfferDiscountType = discountType };

        Assert.Equal(expected, AppStoreMapper.ToSubscriptionSnapshot(transaction, null, 1).IsFreeTrial);
    }

    [Theory]
    [InlineData("PURCHASED", Ownership.Purchased)]
    [InlineData("FAMILY_SHARED", Ownership.FamilyShared)]
    [InlineData("ASSIGNED", Ownership.Assigned)]
    [InlineData("NEW_VALUE", Ownership.Unknown)]
    [InlineData(null, Ownership.Unknown)]
    public void Ownership_maps(string? ownership, Ownership expected)
    {
        Assert.Equal(expected, AppStoreMapper.ToPurchaseSnapshot(OneTime() with { InAppOwnershipType = ownership }).Ownership);
    }

    [Theory]
    [InlineData(null, null, RevocationReason.None)]
    [InlineData(null, 1700000000000L, RevocationReason.Unknown)]
    [InlineData(0, 1700000000000L, RevocationReason.Other)]
    [InlineData(1, 1700000000000L, RevocationReason.AppIssue)]
    [InlineData(7, 1700000000000L, RevocationReason.Unknown)]
    public void Revocation_reason_maps(int? reason, long? revocationDate, RevocationReason expected)
    {
        var transaction = Subscription() with { RevocationReason = reason, RevocationDate = revocationDate };

        Assert.Equal(expected, AppStoreMapper.ToSubscriptionSnapshot(transaction, null, 5).RevocationReason);
    }

    [Fact]
    public void Purchase_maps_line_item_and_dates()
    {
        var snapshot = AppStoreMapper.ToPurchaseSnapshot(OneTime() with { Quantity = 2 });

        Assert.Equal(Store.AppStore, snapshot.Store);
        Assert.Equal(StoreEnvironment.Sandbox, snapshot.Environment);
        Assert.Equal(TestPayloads.TransactionId, snapshot.TransactionId);
        var item = Assert.Single(snapshot.LineItems);
        Assert.Equal("lifetime_unlock", item.ProductId);
        Assert.Equal(2, item.Quantity);
        Assert.Equal(PurchaseState.Purchased, snapshot.State);
        Assert.Equal(Purchase, snapshot.PurchasedAt);
        Assert.Equal(TestPayloads.AccountToken, snapshot.AccountToken);
        Assert.True(snapshot.GrantsAccess());
        Assert.Null(snapshot.PurchaseToken);
    }

    [Theory]
    [InlineData(null, null, PurchaseState.Purchased)]
    [InlineData(1700000000000L, "REFUND_FULL", PurchaseState.Refunded)]
    [InlineData(1700000000000L, null, PurchaseState.Refunded)]
    [InlineData(1700000000000L, "FAMILY_REVOKE", PurchaseState.Canceled)]
    public void Purchase_state_maps(long? revocationDate, string? revocationType, PurchaseState expected)
    {
        var transaction = OneTime() with { RevocationDate = revocationDate, RevocationType = revocationType };

        Assert.Equal(expected, AppStoreMapper.ToPurchaseSnapshot(transaction).State);
    }

    [Fact]
    public void Purchase_without_quantity_has_one()
    {
        Assert.Equal(1, Assert.Single(AppStoreMapper.ToPurchaseSnapshot(OneTime() with { Quantity = null }).LineItems).Quantity);
    }

    [Fact]
    public void Missing_required_values_are_malformed()
    {
        AssertMalformed(() => AppStoreMapper.ToSubscriptionSnapshot(Subscription() with { Environment = "Xcode" }, null, 1));
        AssertMalformed(() => AppStoreMapper.ToSubscriptionSnapshot(Subscription() with { OriginalTransactionId = null }, null, 1));
        AssertMalformed(() => AppStoreMapper.ToSubscriptionSnapshot(Subscription() with { ProductId = "" }, null, 1));
        AssertMalformed(() => AppStoreMapper.ToSubscriptionSnapshot(Subscription() with { ExpiresDate = long.MaxValue }, null, 1));
        AssertMalformed(() => AppStoreMapper.ToPurchaseSnapshot(OneTime() with { ProductId = null }));
        Assert.Throws<ArgumentNullException>(() => AppStoreMapper.ToSubscriptionSnapshot(null!, null, 1));
        Assert.Throws<ArgumentNullException>(() => AppStoreMapper.ToPurchaseSnapshot(null!));
    }

    [Theory]
    [InlineData("Production", StoreEnvironment.Production)]
    [InlineData("Sandbox", StoreEnvironment.Sandbox)]
    [InlineData("Xcode", null)]
    [InlineData("LocalTesting", null)]
    [InlineData(null, null)]
    public void Environment_maps(string? environment, StoreEnvironment? expected)
    {
        Assert.Equal(expected, AppStoreMapper.ToEnvironment(environment));
    }

    [Theory]
    [InlineData("SUBSCRIBED", "INITIAL_BUY", NotificationKind.SubscriptionPurchased)]
    [InlineData("SUBSCRIBED", "RESUBSCRIBE", NotificationKind.SubscriptionPurchased)]
    [InlineData("DID_RENEW", null, NotificationKind.SubscriptionRenewed)]
    [InlineData("DID_RENEW", "BILLING_RECOVERY", NotificationKind.SubscriptionRecovered)]
    [InlineData("DID_CHANGE_RENEWAL_STATUS", "AUTO_RENEW_DISABLED", NotificationKind.SubscriptionRenewalDisabled)]
    [InlineData("DID_CHANGE_RENEWAL_STATUS", "AUTO_RENEW_ENABLED", NotificationKind.SubscriptionRenewalEnabled)]
    [InlineData("DID_CHANGE_RENEWAL_STATUS", null, NotificationKind.Unknown)]
    [InlineData("DID_CHANGE_RENEWAL_PREF", "UPGRADE", NotificationKind.SubscriptionPlanChanged)]
    [InlineData("DID_CHANGE_RENEWAL_PREF", "DOWNGRADE", NotificationKind.SubscriptionPlanChanged)]
    [InlineData("DID_CHANGE_RENEWAL_PREF", null, NotificationKind.SubscriptionPlanChanged)]
    [InlineData("DID_FAIL_TO_RENEW", null, NotificationKind.SubscriptionRenewalFailed)]
    [InlineData("DID_FAIL_TO_RENEW", "GRACE_PERIOD", NotificationKind.SubscriptionInGracePeriod)]
    [InlineData("GRACE_PERIOD_EXPIRED", null, NotificationKind.SubscriptionGracePeriodExpired)]
    [InlineData("EXPIRED", "VOLUNTARY", NotificationKind.SubscriptionExpired)]
    [InlineData("EXPIRED", "BILLING_RETRY", NotificationKind.SubscriptionExpired)]
    [InlineData("EXPIRED", "PRICE_INCREASE", NotificationKind.SubscriptionExpired)]
    [InlineData("EXPIRED", "PRODUCT_NOT_FOR_SALE", NotificationKind.SubscriptionExpired)]
    [InlineData("REVOKE", null, NotificationKind.SubscriptionRevoked)]
    [InlineData("PRICE_INCREASE", "PENDING", NotificationKind.SubscriptionPriceChange)]
    [InlineData("PRICE_INCREASE", "ACCEPTED", NotificationKind.SubscriptionPriceChange)]
    [InlineData("PRICE_CHANGE", null, NotificationKind.SubscriptionPriceChange)]
    [InlineData("RENEWAL_EXTENDED", null, NotificationKind.SubscriptionRenewalExtended)]
    [InlineData("RENEWAL_EXTENSION", "SUMMARY", NotificationKind.SubscriptionRenewalExtended)]
    [InlineData("RENEWAL_EXTENSION", "FAILURE", NotificationKind.SubscriptionRenewalExtended)]
    [InlineData("OFFER_REDEEMED", "UPGRADE", NotificationKind.SubscriptionOfferRedeemed)]
    [InlineData("ONE_TIME_CHARGE", null, NotificationKind.PurchaseCompleted)]
    [InlineData("REFUND", null, NotificationKind.Refunded)]
    [InlineData("REFUND_DECLINED", null, NotificationKind.RefundDeclined)]
    [InlineData("REFUND_REVERSED", null, NotificationKind.RefundReversed)]
    [InlineData("CONSUMPTION_REQUEST", null, NotificationKind.ConsumptionRequest)]
    [InlineData("METADATA_UPDATE", null, NotificationKind.MetadataUpdate)]
    [InlineData("MIGRATION", null, NotificationKind.Migration)]
    [InlineData("RESCIND_CONSENT", null, NotificationKind.ConsentRevoked)]
    [InlineData("EXTERNAL_PURCHASE_TOKEN", "UNREPORTED", NotificationKind.ExternalPurchaseToken)]
    [InlineData("EXTERNAL_PURCHASE_TOKEN", "ACTIVE_TOKEN_REMINDER", NotificationKind.ExternalPurchaseToken)]
    [InlineData("UNCLAIM_SEATS", "SEATS", NotificationKind.SeatsChanged)]
    [InlineData("TEST", null, NotificationKind.Test)]
    [InlineData("SOMETHING_NEW", "CREATED", NotificationKind.Unknown)]
    public void Notification_kind_maps(string type, string? subtype, NotificationKind expected)
    {
        Assert.Equal(expected, AppStoreMapper.ToNotificationKind(type, subtype));
    }

    private static void AssertMalformed(Action action)
    {
        var e = Assert.Throws<SignatureVerificationException>(action);
        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    private static JwsTransaction Subscription() => new()
    {
        TransactionId = TestPayloads.TransactionId,
        OriginalTransactionId = TestPayloads.OriginalTransactionId,
        BundleId = TestPayloads.BundleId,
        ProductId = TestPayloads.ProductId,
        Type = "Auto-Renewable Subscription",
        Environment = "Production",
        PurchaseDate = Purchase.ToUnixTimeMilliseconds(),
        OriginalPurchaseDate = Purchase.AddDays(-30).ToUnixTimeMilliseconds(),
        ExpiresDate = Purchase.AddDays(30).ToUnixTimeMilliseconds(),
        AppAccountToken = TestPayloads.AccountToken,
        InAppOwnershipType = "PURCHASED",
        Price = 4990,
        Currency = "USD",
    };

    private static JwsTransaction OneTime() => new()
    {
        TransactionId = TestPayloads.TransactionId,
        OriginalTransactionId = TestPayloads.TransactionId,
        BundleId = TestPayloads.BundleId,
        ProductId = "lifetime_unlock",
        Type = "Non-Consumable",
        Environment = "Sandbox",
        PurchaseDate = Purchase.ToUnixTimeMilliseconds(),
        Quantity = 1,
        AppAccountToken = TestPayloads.AccountToken,
        InAppOwnershipType = "PURCHASED",
    };
}
