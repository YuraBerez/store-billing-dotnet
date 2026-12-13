using System.Text.Json;
using StoreBilling.GooglePlay.Tests.Models;

namespace StoreBilling.GooglePlay.Tests.Mapping;

public sealed class GooglePlayMapperTests
{
    private const string Token = "test-token-0001";
    private static readonly JsonElement Empty = JsonDocument.Parse("{}").RootElement;

    private static SubscriptionPurchaseLineItem Item(string productId, string? expiry, bool autoRenew = true, decimal? price = null) => new()
    {
        ProductId = productId,
        ExpiryTime = expiry,
        LatestSuccessfulOrderId = "order-" + productId,
        AutoRenewingPlan = new AutoRenewingPlan
        {
            AutoRenewEnabled = autoRenew,
            RecurringPrice = price is null ? null : new Money { CurrencyCode = "EUR", Units = (long)price, Nanos = (int)((price.Value - (long)price.Value) * 1_000_000_000m) },
        },
    };

    private static SubscriptionPurchaseV2 Subscription(string? state = "SUBSCRIPTION_STATE_ACTIVE", params SubscriptionPurchaseLineItem[] items) => new()
    {
        SubscriptionState = state,
        LineItems = items.Length == 0 ? [Item("premium_monthly", "2026-04-01T00:00:00Z")] : items,
    };

    [Theory]
    [InlineData("SUBSCRIPTION_STATE_PENDING", SubscriptionStatus.Pending)]
    [InlineData("SUBSCRIPTION_STATE_ACTIVE", SubscriptionStatus.Active)]
    [InlineData("SUBSCRIPTION_STATE_CANCELED", SubscriptionStatus.Active)]
    [InlineData("SUBSCRIPTION_STATE_IN_GRACE_PERIOD", SubscriptionStatus.GracePeriod)]
    [InlineData("SUBSCRIPTION_STATE_ON_HOLD", SubscriptionStatus.OnHold)]
    [InlineData("SUBSCRIPTION_STATE_PAUSED", SubscriptionStatus.Paused)]
    [InlineData("SUBSCRIPTION_STATE_EXPIRED", SubscriptionStatus.Expired)]
    [InlineData("SUBSCRIPTION_STATE_PENDING_PURCHASE_CANCELED", SubscriptionStatus.Expired)]
    [InlineData("SUBSCRIPTION_STATE_UNSPECIFIED", SubscriptionStatus.Unknown)]
    [InlineData("SUBSCRIPTION_STATE_FUTURE", SubscriptionStatus.Unknown)]
    [InlineData(null, SubscriptionStatus.Unknown)]
    public void Subscription_state_maps_to_status(string? state, SubscriptionStatus expected)
    {
        Assert.Equal(expected, GooglePlayMapper.ToSubscriptionStatus(state));
        Assert.Equal(expected, GooglePlayMapper.ToSubscriptionSnapshot(Token, Subscription(state)).Status);
    }

    [Fact]
    public void Full_sample_maps_every_field()
    {
        var raw = JsonSerializer.Deserialize(RawModelSamples.Subscription, StoreBilling.GooglePlay.Serialization.GooglePlayJsonContext.Default.SubscriptionPurchaseV2)!;

        var snapshot = GooglePlayMapper.ToSubscriptionSnapshot(Token, raw);

        Assert.Equal(Store.GooglePlay, snapshot.Store);
        Assert.Equal(StoreEnvironment.Sandbox, snapshot.Environment);
        Assert.Equal(Token, snapshot.SubscriptionId);
        Assert.Equal(["premium_monthly", "addon_prepaid"], snapshot.ProductIds);
        Assert.Equal(SubscriptionStatus.Active, snapshot.Status);
        Assert.Equal(new DateTimeOffset(2026, 4, 1, 10, 20, 30, TimeSpan.Zero).AddTicks(1234567), snapshot.ExpiresAt);
        Assert.Null(snapshot.GracePeriodEndsAt);
        Assert.Equal(new DateTimeOffset(2026, 3, 1, 10, 20, 30, 123, TimeSpan.Zero), snapshot.StartedAt);
        Assert.Equal("GPA.0000-0000-0000-00001..0", snapshot.LatestTransactionId);
        Assert.Equal(RawModelSamples.LinkedToken, snapshot.LinkedPurchaseToken);
        Assert.True(snapshot.AutoRenews);
        Assert.Equal("premium_yearly", snapshot.RenewalProductId);
        Assert.Equal(OfferType.OfferCode, snapshot.OfferType);
        Assert.Equal(4.99m, snapshot.Price);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Equal(RawModelSamples.AccountId, snapshot.AccountToken);
        Assert.Equal(Ownership.Purchased, snapshot.Ownership);
        Assert.True(snapshot.IsAcknowledged);
        Assert.Equal(RevocationReason.None, snapshot.RevocationReason);
    }

    [Fact]
    public void Full_sample_maps_every_line_item()
    {
        var raw = JsonSerializer.Deserialize(RawModelSamples.Subscription, StoreBilling.GooglePlay.Serialization.GooglePlayJsonContext.Default.SubscriptionPurchaseV2)!;

        var snapshot = GooglePlayMapper.ToSubscriptionSnapshot(Token, raw);

        Assert.Equal(
            [
                new LineItem
                {
                    ProductId = "premium_monthly",
                    PlanId = "monthly",
                    OfferId = "intro",
                    ExpiresAt = new DateTimeOffset(2026, 4, 1, 10, 20, 30, TimeSpan.Zero).AddTicks(1234567),
                },
                new LineItem
                {
                    ProductId = "addon_prepaid",
                    ExpiresAt = new DateTimeOffset(2026, 3, 15, 0, 0, 0, TimeSpan.Zero),
                },
            ],
            snapshot.LineItems);
    }

    [Fact]
    public void Line_items_without_a_product_id_are_skipped()
    {
        var subscription = Subscription(
            "SUBSCRIPTION_STATE_ACTIVE",
            new SubscriptionPurchaseLineItem { ExpiryTime = "2026-05-01T00:00:00Z" },
            Item("premium_monthly", null) with { OfferDetails = new OfferDetails { BasePlanId = "monthly" } });

        var snapshot = GooglePlayMapper.ToSubscriptionSnapshot(Token, subscription);

        var item = Assert.Single(snapshot.LineItems);
        Assert.Equal(new LineItem { ProductId = "premium_monthly", PlanId = "monthly" }, item);
        Assert.Equal(["premium_monthly"], snapshot.ProductIds);
    }

    [Fact]
    public void Mapper_does_not_set_the_observed_time()
    {
        Assert.Null(GooglePlayMapper.ToSubscriptionSnapshot(Token, Subscription()).ObservedAt);
        Assert.Null(GooglePlayMapper.ToPurchaseSnapshot(Token, new ProductPurchaseV2()).ObservedAt);
    }

    [Fact]
    public void Bundle_uses_the_item_with_the_latest_expiry()
    {
        var subscription = Subscription(
            "SUBSCRIPTION_STATE_ACTIVE",
            Item("addon", "2026-03-15T00:00:00Z", price: 1.5m),
            Item("premium_monthly", "2026-04-01T00:00:00Z", price: 4.99m),
            Item("premium_monthly", null));

        var snapshot = GooglePlayMapper.ToSubscriptionSnapshot(Token, subscription);

        Assert.Equal(["addon", "premium_monthly"], snapshot.ProductIds);
        Assert.Equal(new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero), snapshot.ExpiresAt);
        Assert.Equal("order-premium_monthly", snapshot.LatestTransactionId);
        Assert.Equal(4.99m, snapshot.Price);
        Assert.Equal("EUR", snapshot.Currency);
    }

    [Fact]
    public void No_line_items_gives_an_empty_snapshot()
    {
        var snapshot = GooglePlayMapper.ToSubscriptionSnapshot(Token, new SubscriptionPurchaseV2 { SubscriptionState = "SUBSCRIPTION_STATE_PENDING", LatestOrderId = "GPA.0000-0000-0000-00009" });

        Assert.Empty(snapshot.ProductIds);
        Assert.Empty(snapshot.LineItems);
        Assert.Null(snapshot.ExpiresAt);
        Assert.Equal("GPA.0000-0000-0000-00009", snapshot.LatestTransactionId);
        Assert.Equal(OfferType.None, snapshot.OfferType);
        Assert.False(snapshot.AutoRenews);
        Assert.False(snapshot.IsAcknowledged);
        Assert.Equal(StoreEnvironment.Production, snapshot.Environment);
    }

    [Fact]
    public void Grace_period_ends_at_the_expiry_time()
    {
        var snapshot = GooglePlayMapper.ToSubscriptionSnapshot(Token, Subscription("SUBSCRIPTION_STATE_IN_GRACE_PERIOD"));

        Assert.Equal(snapshot.ExpiresAt, snapshot.GracePeriodEndsAt);
        Assert.NotNull(snapshot.GracePeriodEndsAt);
    }

    [Fact]
    public void Canceled_has_no_auto_renew_and_access_until_expiry()
    {
        var snapshot = GooglePlayMapper.ToSubscriptionSnapshot(Token, Subscription("SUBSCRIPTION_STATE_CANCELED", Item("premium_monthly", "2026-04-01T00:00:00Z", autoRenew: false)));

        Assert.False(snapshot.AutoRenews);
        Assert.True(snapshot.GrantsAccess(new DateTimeOffset(2026, 3, 31, 0, 0, 0, TimeSpan.Zero)));
        Assert.False(snapshot.GrantsAccess(new DateTimeOffset(2026, 4, 2, 0, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Prepaid_plan_has_no_auto_renew_and_no_price()
    {
        var item = new SubscriptionPurchaseLineItem { ProductId = "premium_prepaid", ExpiryTime = "2026-04-01T00:00:00Z", PrepaidPlan = new PrepaidPlan() };

        var snapshot = GooglePlayMapper.ToSubscriptionSnapshot(Token, Subscription("SUBSCRIPTION_STATE_ACTIVE", item));

        Assert.False(snapshot.AutoRenews);
        Assert.Null(snapshot.Price);
        Assert.Null(snapshot.Currency);
    }

    public static TheoryData<OfferPhase?, SignupPromotion?, OfferType> Offers => new()
    {
        { null, null, OfferType.None },
        { new OfferPhase { BasePrice = Empty }, null, OfferType.None },
        { new OfferPhase { ProrationPeriod = Empty }, null, OfferType.None },
        { new OfferPhase { FreeTrial = Empty }, null, OfferType.Introductory },
        { new OfferPhase { IntroductoryPrice = Empty }, null, OfferType.Introductory },
        { new OfferPhase(), null, OfferType.Unknown },
        { new OfferPhase { BasePrice = Empty }, new SignupPromotion { OneTimeCode = Empty }, OfferType.OfferCode },
        { null, new SignupPromotion { VanityCode = Empty }, OfferType.OfferCode },
    };

    [Theory]
    [MemberData(nameof(Offers))]
    public void Offer_phase_and_promotion_map_to_offer_type(OfferPhase? phase, SignupPromotion? promotion, OfferType expected)
    {
        var item = Item("premium_monthly", "2026-04-01T00:00:00Z") with { OfferPhase = phase, SignupPromotion = promotion };

        Assert.Equal(expected, GooglePlayMapper.ToSubscriptionSnapshot(Token, Subscription("SUBSCRIPTION_STATE_ACTIVE", item)).OfferType);
    }

    [Fact]
    public void Only_the_free_trial_phase_is_a_free_trial()
    {
        bool IsFreeTrial(OfferPhase? phase) => GooglePlayMapper.ToSubscriptionSnapshot(
            Token, Subscription("SUBSCRIPTION_STATE_ACTIVE", Item("premium_monthly", "2026-04-01T00:00:00Z") with { OfferPhase = phase })).IsFreeTrial;

        Assert.True(IsFreeTrial(new OfferPhase { FreeTrial = Empty }));
        Assert.False(IsFreeTrial(new OfferPhase { IntroductoryPrice = Empty }));
        Assert.False(IsFreeTrial(new OfferPhase { BasePrice = Empty }));
        Assert.False(IsFreeTrial(null));
    }

    [Theory]
    [InlineData("SCHEDULED", "premium_yearly")]
    [InlineData("COMPLETED", "deferred_product")]
    [InlineData(null, "deferred_product")]
    public void Renewal_product_prefers_a_scheduled_transition(string? state, string expected)
    {
        var item = Item("premium_monthly", "2026-04-01T00:00:00Z") with
        {
            DeferredItemReplacement = new DeferredItemReplacement { ProductId = "deferred_product" },
        };
        item = item with
        {
            AutoRenewingPlan = item.AutoRenewingPlan! with
            {
                PlanTransitionDetails = new PlanTransitionDetails { ProductId = "premium_yearly", TransitionInfo = state is null ? null : new TransitionInfo { TransitionState = state } },
            },
        };

        Assert.Equal(expected, GooglePlayMapper.ToSubscriptionSnapshot(Token, Subscription("SUBSCRIPTION_STATE_ACTIVE", item)).RenewalProductId);
    }

    [Fact]
    public void No_transition_and_no_replacement_has_no_renewal_product()
    {
        Assert.Null(GooglePlayMapper.ToSubscriptionSnapshot(Token, Subscription()).RenewalProductId);
    }

    [Theory]
    [InlineData("ACKNOWLEDGEMENT_STATE_ACKNOWLEDGED", true)]
    [InlineData("ACKNOWLEDGEMENT_STATE_PENDING", false)]
    [InlineData("ACKNOWLEDGEMENT_STATE_UNSPECIFIED", false)]
    [InlineData(null, false)]
    public void Acknowledgement_state_maps(string? state, bool expected)
    {
        Assert.Equal(expected, GooglePlayMapper.ToSubscriptionSnapshot(Token, Subscription() with { AcknowledgementState = state }).IsAcknowledged);
        Assert.Equal(expected, GooglePlayMapper.ToPurchaseSnapshot(Token, Purchase("PURCHASED") with { AcknowledgementState = state }).IsAcknowledged);
    }

    [Fact]
    public void Price_with_nanos_is_exact()
    {
        var item = Item("premium_monthly", "2026-04-01T00:00:00Z") with
        {
            AutoRenewingPlan = new AutoRenewingPlan { RecurringPrice = new Money { CurrencyCode = "JPY", Units = 1200, Nanos = 0 } },
        };

        var snapshot = GooglePlayMapper.ToSubscriptionSnapshot(Token, Subscription("SUBSCRIPTION_STATE_ACTIVE", item));

        Assert.Equal(1200m, snapshot.Price);
        Assert.Equal("JPY", snapshot.Currency);
    }

    [Fact]
    public void Invalid_time_is_a_non_transient_api_error()
    {
        var e = Assert.Throws<StoreApiException>(() => GooglePlayMapper.ToSubscriptionSnapshot(Token, Subscription("SUBSCRIPTION_STATE_ACTIVE", Item("premium_monthly", "yesterday"))));

        Assert.False(e.IsTransient);
    }

    [Fact]
    public void Invalid_money_is_a_non_transient_api_error()
    {
        var item = Item("premium_monthly", "2026-04-01T00:00:00Z") with
        {
            AutoRenewingPlan = new AutoRenewingPlan { RecurringPrice = new Money { Units = 1, Nanos = -5 } },
        };

        Assert.False(Assert.Throws<StoreApiException>(() => GooglePlayMapper.ToSubscriptionSnapshot(Token, Subscription("SUBSCRIPTION_STATE_ACTIVE", item))).IsTransient);
    }

    [Fact]
    public void Arguments_are_checked()
    {
        Assert.ThrowsAny<ArgumentException>(() => GooglePlayMapper.ToSubscriptionSnapshot("", Subscription()));
        Assert.Throws<ArgumentNullException>(() => GooglePlayMapper.ToSubscriptionSnapshot(Token, null!));
        Assert.ThrowsAny<ArgumentException>(() => GooglePlayMapper.ToPurchaseSnapshot("", Purchase("PURCHASED")));
        Assert.Throws<ArgumentNullException>(() => GooglePlayMapper.ToPurchaseSnapshot(Token, null!));
        Assert.Throws<ArgumentNullException>(() => GooglePlayMapper.ToNotificationKind(null!));
    }

    private static ProductPurchaseV2 Purchase(string? state, params ProductLineItem[] items) => new()
    {
        PurchaseStateContext = state is null ? null : new PurchaseStateContext { PurchaseState = state },
        ProductLineItem = items.Length == 0
            ? [new ProductLineItem { ProductId = "lifetime_unlock", ProductOfferDetails = new ProductOfferDetails { Quantity = 1, RefundableQuantity = 1 } }]
            : items,
    };

    private static ProductLineItem ProductItem(string id, int? quantity, int? refundable) =>
        new() { ProductId = id, ProductOfferDetails = new ProductOfferDetails { Quantity = quantity, RefundableQuantity = refundable } };

    [Theory]
    [InlineData("PURCHASED", PurchaseState.Purchased)]
    [InlineData("PENDING", PurchaseState.Pending)]
    [InlineData("CANCELLED", PurchaseState.Canceled)]
    [InlineData("PURCHASE_STATE_UNSPECIFIED", PurchaseState.Unknown)]
    [InlineData("FUTURE_STATE", PurchaseState.Unknown)]
    [InlineData(null, PurchaseState.Unknown)]
    public void Purchase_state_maps(string? state, PurchaseState expected)
    {
        Assert.Equal(expected, GooglePlayMapper.ToPurchaseSnapshot(Token, Purchase(state)).State);
    }

    [Fact]
    public void Full_refund_of_every_item_is_refunded()
    {
        var purchase = Purchase("PURCHASED", ProductItem("a", 2, 0), ProductItem("b", null, 0));

        Assert.Equal(PurchaseState.Refunded, GooglePlayMapper.ToPurchaseSnapshot(Token, purchase).State);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(0, 0)]
    [InlineData(2, null)]
    public void Partial_or_unknown_refund_stays_purchased(int? quantity, int? refundable)
    {
        var purchase = Purchase("PURCHASED", ProductItem("a", 2, 0), ProductItem("b", quantity, refundable));

        Assert.Equal(PurchaseState.Purchased, GooglePlayMapper.ToPurchaseSnapshot(Token, purchase).State);
    }

    [Fact]
    public void Purchase_without_items_is_purchased_with_no_line_items()
    {
        var snapshot = GooglePlayMapper.ToPurchaseSnapshot(Token, new ProductPurchaseV2 { PurchaseStateContext = new PurchaseStateContext { PurchaseState = "PURCHASED" } });

        Assert.Equal(PurchaseState.Purchased, snapshot.State);
        Assert.Empty(snapshot.LineItems);
    }

    [Fact]
    public void Full_product_sample_maps_every_field()
    {
        var raw = JsonSerializer.Deserialize(RawModelSamples.ProductPurchase, StoreBilling.GooglePlay.Serialization.GooglePlayJsonContext.Default.ProductPurchaseV2)!;

        var snapshot = GooglePlayMapper.ToPurchaseSnapshot(Token, raw);

        Assert.Equal(Store.GooglePlay, snapshot.Store);
        Assert.Equal(StoreEnvironment.Sandbox, snapshot.Environment);
        Assert.Equal("GPA.0000-0000-0000-00002", snapshot.TransactionId);
        Assert.Equal(Token, snapshot.PurchaseToken);
        var item = Assert.Single(snapshot.LineItems);
        Assert.Equal(new LineItem { ProductId = "lifetime_unlock", Quantity = 2, PurchaseOptionId = "buy", PlanId = "buy", OfferId = "launch" }, item);
        Assert.Equal(PurchaseState.Purchased, snapshot.State);
        Assert.Equal(new DateTimeOffset(2026, 3, 1, 10, 20, 30, TimeSpan.Zero), snapshot.PurchasedAt);
        Assert.Equal(RawModelSamples.AccountId, snapshot.AccountToken);
        Assert.Equal(Ownership.Purchased, snapshot.Ownership);
        Assert.False(snapshot.IsAcknowledged);
    }

    [Fact]
    public void Product_items_without_an_id_are_skipped_and_quantity_defaults_to_one()
    {
        var purchase = Purchase("PURCHASED", new ProductLineItem(), new ProductLineItem { ProductId = "lifetime_unlock" });

        var snapshot = GooglePlayMapper.ToPurchaseSnapshot(Token, purchase);

        Assert.Equal(1, Assert.Single(snapshot.LineItems).Quantity);
        Assert.Equal(StoreEnvironment.Production, snapshot.Environment);
        Assert.Null(snapshot.PurchasedAt);
    }

    public static TheoryData<DeveloperNotification, NotificationKind> Kinds()
    {
        var data = new TheoryData<DeveloperNotification, NotificationKind>();
        foreach (var (code, kind) in SubscriptionCodes)
        {
            data.Add(new DeveloperNotification { SubscriptionNotification = new SubscriptionNotification { NotificationType = code } }, kind);
        }

        data.Add(new DeveloperNotification { OneTimeProductNotification = new OneTimeProductNotification { NotificationType = 1 } }, NotificationKind.PurchaseCompleted);
        data.Add(new DeveloperNotification { OneTimeProductNotification = new OneTimeProductNotification { NotificationType = 2 } }, NotificationKind.PurchaseCanceled);
        data.Add(new DeveloperNotification { OneTimeProductNotification = new OneTimeProductNotification { NotificationType = 3 } }, NotificationKind.Unknown);
        data.Add(new DeveloperNotification { VoidedPurchaseNotification = new VoidedPurchaseNotification { ProductType = 1, RefundType = 1 } }, NotificationKind.Refunded);
        data.Add(new DeveloperNotification { VoidedPurchaseNotification = new VoidedPurchaseNotification { ProductType = 2, RefundType = 2 } }, NotificationKind.Refunded);
        data.Add(new DeveloperNotification { PendingRefundReviewNotification = new PendingRefundReviewNotification() }, NotificationKind.RefundReviewRequested);
        data.Add(new DeveloperNotification { TestNotification = new TestNotification() }, NotificationKind.Test);
        data.Add(new DeveloperNotification(), NotificationKind.Unknown);
        foreach (var code in new int?[] { 14, 15, 16, 23, null })
        {
            data.Add(new DeveloperNotification { SubscriptionNotification = new SubscriptionNotification { NotificationType = code } }, NotificationKind.Unknown);
        }

        return data;
    }

    private static readonly (int Code, NotificationKind Kind)[] SubscriptionCodes =
    [
        (1, NotificationKind.SubscriptionRecovered),
        (2, NotificationKind.SubscriptionRenewed),
        (3, NotificationKind.SubscriptionRenewalDisabled),
        (4, NotificationKind.SubscriptionPurchased),
        (5, NotificationKind.SubscriptionOnHold),
        (6, NotificationKind.SubscriptionInGracePeriod),
        (7, NotificationKind.SubscriptionRenewalEnabled),
        (8, NotificationKind.SubscriptionPriceChange),
        (9, NotificationKind.SubscriptionRenewalExtended),
        (10, NotificationKind.SubscriptionPaused),
        (11, NotificationKind.SubscriptionPauseScheduleChanged),
        (12, NotificationKind.SubscriptionRevoked),
        (13, NotificationKind.SubscriptionExpired),
        (17, NotificationKind.SubscriptionPlanChanged),
        (18, NotificationKind.SubscriptionRenewalDisabled),
        (19, NotificationKind.SubscriptionPriceChange),
        (20, NotificationKind.SubscriptionPendingPurchaseCanceled),
        (21, NotificationKind.SubscriptionPlanChanged),
        (22, NotificationKind.SubscriptionPriceChange),
    ];

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Notification_maps_to_kind(DeveloperNotification notification, NotificationKind expected)
    {
        Assert.Equal(expected, GooglePlayMapper.ToNotificationKind(notification));
    }

    [Fact]
    public void Every_documented_subscription_code_has_a_known_kind()
    {
        int[] documented = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 17, 18, 19, 20, 21, 22];

        foreach (var code in documented)
        {
            var kind = GooglePlayMapper.ToNotificationKind(new DeveloperNotification { SubscriptionNotification = new SubscriptionNotification { NotificationType = code } });
            Assert.NotEqual(NotificationKind.Unknown, kind);
        }
    }
}
