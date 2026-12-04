namespace StoreBilling.Entitlements.Tests.Fakes;

/// <summary>Synthetic subjects, grants and a catalog for the tests.</summary>
internal static class TestData
{
    public static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public static readonly EntitlementSubject Alice = EntitlementSubject.User("user-0001");

    public static readonly EntitlementSubject Bob = EntitlementSubject.User("user-0002");

    /// <summary>An active App Store subscription of premium_monthly for Alice, observed at T0, expiring at T0 + 30 days.</summary>
    public static StoreGrant Subscription(string storeKey = "1000000000000001") => new()
    {
        Store = Store.AppStore,
        Environment = StoreEnvironment.Production,
        Kind = GrantKind.Subscription,
        StoreKey = storeKey,
        Subject = Alice,
        AccountToken = "6f9619ff-8b86-d011-b42d-00cf4fc964ff",
        Items = [new LineItem { ProductId = "premium_monthly" }],
        SubscriptionStatus = SubscriptionStatus.Active,
        ExpiresAt = T0.AddDays(30),
        ObservedAt = T0,
        UpdatedAt = T0,
    };

    /// <summary>A purchased Google Play one-time product lifetime_unlock for Alice, observed at T0.</summary>
    public static StoreGrant Purchase(string storeKey = "test-token-0001") => new()
    {
        Store = Store.GooglePlay,
        Environment = StoreEnvironment.Production,
        Kind = GrantKind.Purchase,
        StoreKey = storeKey,
        Subject = Alice,
        Items = [new LineItem { ProductId = "lifetime_unlock", PurchaseOptionId = "buy", PlanId = "buy" }],
        PurchaseState = PurchaseState.Purchased,
        ObservedAt = T0,
        UpdatedAt = T0,
    };

    public const string AliceToken = "6f9619ff-8b86-d011-b42d-00cf4fc964ff";

    public const string BobToken = "00000000-0000-4000-8000-000000000002";

    /// <summary>
    /// An App Store premium_monthly subscription snapshot with Alice's token, observed at T0 + 1 hour,
    /// expiring at T0 + 30 days.
    /// </summary>
    public static SubscriptionSnapshot AppStoreSnapshot(
        SubscriptionStatus status = SubscriptionStatus.Active,
        string? accountToken = AliceToken,
        DateTimeOffset? observedAt = null,
        string subscriptionId = "1000000000000001") => new()
        {
            Store = Store.AppStore,
            Environment = StoreEnvironment.Production,
            SubscriptionId = subscriptionId,
            ProductIds = ["premium_monthly"],
            LineItems = [new LineItem { ProductId = "premium_monthly" }],
            Status = status,
            ExpiresAt = T0.AddDays(30),
            AccountToken = accountToken,
            ObservedAt = observedAt ?? T0.AddHours(1),
        };

    /// <summary>
    /// A Google Play premium (base plan monthly) subscription snapshot with Alice's token, observed at
    /// T0 + 1 hour, expiring at T0 + 30 days.
    /// </summary>
    public static SubscriptionSnapshot GoogleSnapshot(
        string purchaseToken,
        SubscriptionStatus status = SubscriptionStatus.Active,
        string? linkedPurchaseToken = null,
        DateTimeOffset? observedAt = null,
        string? accountToken = AliceToken) => new()
        {
            Store = Store.GooglePlay,
            Environment = StoreEnvironment.Production,
            SubscriptionId = purchaseToken,
            ProductIds = ["premium"],
            LineItems = [new LineItem { ProductId = "premium", PlanId = "monthly", ExpiresAt = T0.AddDays(30) }],
            Status = status,
            ExpiresAt = T0.AddDays(30),
            AccountToken = accountToken,
            LinkedPurchaseToken = linkedPurchaseToken,
            ObservedAt = observedAt ?? T0.AddHours(1),
        };

    /// <summary>A Google Play lifetime_unlock purchase snapshot with Alice's token, observed at T0 + 1 hour.</summary>
    public static PurchaseSnapshot PurchaseSnapshot(
        PurchaseState state = PurchaseState.Purchased,
        string? accountToken = AliceToken,
        DateTimeOffset? observedAt = null,
        string? purchaseToken = "test-token-0001",
        string? transactionId = "GPA.0000-0000-0000-00001") => new()
        {
            Store = Store.GooglePlay,
            Environment = StoreEnvironment.Production,
            PurchaseToken = purchaseToken,
            TransactionId = transactionId,
            LineItems = [new LineItem { ProductId = "lifetime_unlock", PurchaseOptionId = "buy", PlanId = "buy" }],
            State = state,
            AccountToken = accountToken,
            ObservedAt = observedAt ?? T0.AddHours(1),
        };

    public static ManualGrant Manual(string entitlementKey = "premium", Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        Subject = Alice,
        EntitlementKey = entitlementKey,
        StartsAt = T0,
        Reason = "support case",
        GrantedBy = "admin-0001",
        GrantedAt = T0,
    };

    /// <summary>
    /// Features offline_maps, no_ads, export. Entitlements premium (offline_maps, no_ads) and pro (export).
    /// App Store premium_monthly → premium; Google Play premium (any plan) → premium,
    /// premium + plan yearly → pro; Google Play lifetime_unlock → premium; Google Play trial_only → nothing.
    /// </summary>
    public static EntitlementCatalog Catalog(string? version = "v1") => EntitlementCatalog.Create(
        [new FeatureDefinition("offline_maps"), new FeatureDefinition("no_ads"), new FeatureDefinition("export")],
        [
            new EntitlementDefinition("premium") { FeatureKeys = ["offline_maps", "no_ads"] },
            new EntitlementDefinition("pro") { FeatureKeys = ["export"] },
        ],
        [
            new ProductMapping(new ProductRef { Store = Store.AppStore, ProductId = "premium_monthly" }) { EntitlementKeys = ["premium"] },
            new ProductMapping(new ProductRef { Store = Store.GooglePlay, ProductId = "premium" }) { EntitlementKeys = ["premium"] },
            new ProductMapping(new ProductRef { Store = Store.GooglePlay, ProductId = "premium", PlanId = "yearly" }) { EntitlementKeys = ["pro"] },
            new ProductMapping(new ProductRef { Store = Store.GooglePlay, ProductId = "lifetime_unlock" }) { EntitlementKeys = ["premium"] },
            new ProductMapping(new ProductRef { Store = Store.GooglePlay, ProductId = "trial_only" }),
        ],
        version);
}
