using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Service;

public class ReadPathTests
{
    [Fact]
    public async Task Active_subscription_gives_the_mapped_entitlement_and_its_features()
    {
        var harness = new ServiceHarness();
        await harness.Store.UpsertStoreGrantAsync(TestData.Subscription());

        var access = await harness.Service.GetAccessAsync(TestData.Alice);

        Assert.Equal(TestData.Alice, access.Subject);
        Assert.Equal(harness.Clock.GetUtcNow(), access.EvaluatedAt);
        var entitlement = Assert.Single(access.Entitlements);
        Assert.Equal("premium", entitlement.Key);
        Assert.Equal(TestData.T0.AddDays(30), entitlement.EndsAt);
        Assert.Equal("1000000000000001", Assert.Single(entitlement.StoreSources).StoreKey);
        Assert.Empty(entitlement.ManualSources);
        Assert.Equal(["no_ads", "offline_maps"], access.Features.Order(StringComparer.Ordinal));
        Assert.True(access.HasFeature("no_ads"));
        Assert.False(access.HasFeature("export"));
        Assert.True(access.HasEntitlement("premium"));
        Assert.False(access.HasEntitlement("pro"));
        Assert.Empty(access.UnknownEntitlementKeys);
        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Alice, "export"));
        Assert.True(await harness.Service.HasEntitlementAsync(TestData.Alice, "premium"));
        Assert.False(await harness.Service.HasEntitlementAsync(TestData.Bob, "premium"));
    }

    [Fact]
    public async Task No_grants_give_an_empty_access_set()
    {
        var harness = new ServiceHarness();

        var access = await harness.Service.GetAccessAsync(TestData.Bob);

        Assert.Empty(access.Entitlements);
        Assert.Empty(access.Features);
        Assert.Empty(access.UnknownEntitlementKeys);
    }

    [Theory]
    [InlineData(SubscriptionStatus.Refunded)]
    [InlineData(SubscriptionStatus.Revoked)]
    [InlineData(SubscriptionStatus.OnHold)]
    [InlineData(SubscriptionStatus.Paused)]
    [InlineData(SubscriptionStatus.Pending)]
    [InlineData(SubscriptionStatus.Expired)]
    [InlineData(SubscriptionStatus.Unknown)]
    public async Task A_status_without_access_gives_nothing_before_ExpiresAt(SubscriptionStatus status)
    {
        var harness = new ServiceHarness();
        await harness.Store.UpsertStoreGrantAsync(TestData.Subscription() with { SubscriptionStatus = status });

        Assert.False(await harness.Service.HasEntitlementAsync(TestData.Alice, "premium"));
    }

    [Fact]
    public async Task Access_ends_at_ExpiresAt_and_the_now_argument_wins_over_the_clock()
    {
        var harness = new ServiceHarness();
        await harness.Store.UpsertStoreGrantAsync(TestData.Subscription());
        var end = TestData.T0.AddDays(30);

        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "no_ads", end.AddTicks(-1)));
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Alice, "no_ads", end));
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Alice, "no_ads", TestData.T0.AddDays(31)));
        Assert.Equal(end, (await harness.Service.GetAccessAsync(TestData.Alice, end)).EvaluatedAt);
    }

    [Fact]
    public async Task Superseded_grant_gives_nothing()
    {
        var harness = new ServiceHarness();
        await harness.Store.UpsertStoreGrantAsync(TestData.Subscription());
        await harness.Store.MarkSupersededAsync(Store.AppStore, "1000000000000001", "1000000000000002");

        Assert.Empty((await harness.Service.GetAccessAsync(TestData.Alice)).Entitlements);
    }

    [Fact]
    public async Task An_item_that_ended_gives_nothing_while_the_other_items_still_grant()
    {
        var harness = new ServiceHarness();
        var now = harness.Clock.GetUtcNow();
        await harness.Store.UpsertStoreGrantAsync(TestData.Subscription() with
        {
            Store = Store.GooglePlay,
            StoreKey = "test-token-0001",
            ExpiresAt = now.AddDays(10),
            Items =
            [
                new LineItem { ProductId = "premium", PlanId = "monthly", ExpiresAt = now.AddDays(10) },
                new LineItem { ProductId = "premium", PlanId = "yearly", ExpiresAt = now },
            ],
        });

        var access = await harness.Service.GetAccessAsync(TestData.Alice);

        Assert.Equal("premium", Assert.Single(access.Entitlements).Key);
        Assert.False(access.HasFeature("export"));
    }

    [Fact]
    public async Task Grace_period_grants_every_item_until_it_ends()
    {
        var harness = new ServiceHarness();
        var now = harness.Clock.GetUtcNow();
        await harness.Store.UpsertStoreGrantAsync(TestData.Subscription() with
        {
            Store = Store.GooglePlay,
            StoreKey = "test-token-0001",
            SubscriptionStatus = SubscriptionStatus.GracePeriod,
            ExpiresAt = now.AddDays(-1),
            GracePeriodEndsAt = now.AddDays(3),
            Items = [new LineItem { ProductId = "premium", PlanId = "yearly", ExpiresAt = now.AddDays(-1) }],
        });

        var access = await harness.Service.GetAccessAsync(TestData.Alice);

        Assert.Equal(["premium", "pro"], access.Entitlements.Select(e => e.Key));
        Assert.All(access.Entitlements, e => Assert.Equal(now.AddDays(3), e.EndsAt));
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Alice, "export", now.AddDays(3)));
    }

    [Fact]
    public async Task Grace_period_without_a_known_end_grants_with_no_end()
    {
        var harness = new ServiceHarness();
        await harness.Store.UpsertStoreGrantAsync(TestData.Subscription() with
        {
            SubscriptionStatus = SubscriptionStatus.GracePeriod,
            ExpiresAt = TestData.T0,
            GracePeriodEndsAt = null,
        });

        var entitlement = Assert.Single((await harness.Service.GetAccessAsync(TestData.Alice)).Entitlements);

        Assert.Null(entitlement.EndsAt);
    }

    [Fact]
    public async Task Purchase_grants_with_no_end_until_it_is_refunded()
    {
        var harness = new ServiceHarness();
        await harness.Store.UpsertStoreGrantAsync(TestData.Purchase());

        var access = await harness.Service.GetAccessAsync(TestData.Alice);

        var entitlement = Assert.Single(access.Entitlements);
        Assert.Equal("premium", entitlement.Key);
        Assert.Null(entitlement.EndsAt);

        await harness.Store.UpsertStoreGrantAsync(TestData.Purchase() with { PurchaseState = PurchaseState.Refunded, ObservedAt = TestData.T0.AddHours(1) });
        Assert.False(await harness.Service.HasEntitlementAsync(TestData.Alice, "premium"));
    }

    [Fact]
    public async Task Known_product_without_entitlements_and_unknown_product_give_nothing()
    {
        var harness = new ServiceHarness();
        await harness.Store.UpsertStoreGrantAsync(TestData.Purchase("t-1") with { Items = [new LineItem { ProductId = "trial_only" }] });
        await harness.Store.UpsertStoreGrantAsync(TestData.Purchase("t-2") with { Items = [new LineItem { ProductId = "not_in_catalog" }] });

        var access = await harness.Service.GetAccessAsync(TestData.Alice);

        Assert.Empty(access.Entitlements);
        Assert.Empty(access.UnknownEntitlementKeys);
    }

    [Fact]
    public async Task Manual_grant_gives_its_entitlement_and_an_unknown_key_is_listed()
    {
        var harness = new ServiceHarness();
        await harness.Store.AddManualGrantAsync(TestData.Manual("pro"));
        await harness.Store.AddManualGrantAsync(TestData.Manual("retired_plan"));

        var access = await harness.Service.GetAccessAsync(TestData.Alice);

        var entitlement = Assert.Single(access.Entitlements);
        Assert.Equal("pro", entitlement.Key);
        Assert.Null(entitlement.EndsAt);
        Assert.Single(entitlement.ManualSources);
        Assert.Equal(["export"], access.Features);
        Assert.Equal(["retired_plan"], access.UnknownEntitlementKeys);
        Assert.False(access.HasEntitlement("retired_plan"));
    }

    [Fact]
    public async Task Sources_are_combined_and_EndsAt_is_the_latest_end()
    {
        var harness = new ServiceHarness();
        var now = harness.Clock.GetUtcNow();
        await harness.Store.UpsertStoreGrantAsync(TestData.Subscription() with { ExpiresAt = now.AddDays(5) });
        await harness.Store.UpsertStoreGrantAsync(TestData.Subscription("1000000000000002") with { ExpiresAt = now.AddDays(2) });
        await harness.Store.AddManualGrantAsync(TestData.Manual() with { EndsAt = now.AddDays(9) });

        var entitlement = Assert.Single((await harness.Service.GetAccessAsync(TestData.Alice)).Entitlements);

        Assert.Equal(now.AddDays(9), entitlement.EndsAt);
        Assert.Equal(2, entitlement.StoreSources.Count);
        Assert.Single(entitlement.ManualSources);

        await harness.Store.AddManualGrantAsync(TestData.Manual());
        entitlement = Assert.Single((await harness.Service.GetAccessAsync(TestData.Alice)).Entitlements);
        Assert.Null(entitlement.EndsAt);
    }

    [Fact]
    public async Task A_grant_with_two_items_of_one_entitlement_is_one_source()
    {
        var harness = new ServiceHarness();
        await harness.Store.UpsertStoreGrantAsync(TestData.Subscription() with
        {
            Items = [new LineItem { ProductId = "premium_monthly" }, new LineItem { ProductId = "premium_monthly", OfferId = "intro" }],
        });

        var entitlement = Assert.Single((await harness.Service.GetAccessAsync(TestData.Alice)).Entitlements);

        Assert.Single(entitlement.StoreSources);
    }

    [Fact]
    public async Task Rows_from_the_store_are_checked_again()
    {
        var store = new UnfilteredStore();
        var harness = new ServiceHarness(store: store);
        store.Active = new ActiveGrants(
            [TestData.Subscription() with { SubscriptionStatus = SubscriptionStatus.Refunded }],
            [TestData.Manual() with { RevokedAt = TestData.T0 }]);

        var access = await harness.Service.GetAccessAsync(TestData.Alice);

        Assert.Empty(access.Entitlements);
        Assert.Empty(access.UnknownEntitlementKeys);
    }

    [Fact]
    public async Task A_catalog_save_takes_effect_for_stored_grants_at_once()
    {
        var harness = new ServiceHarness();
        await harness.Store.UpsertStoreGrantAsync(TestData.Purchase() with { Items = [new LineItem { ProductId = "trial_only" }] });
        Assert.Empty((await harness.Service.GetAccessAsync(TestData.Alice)).Entitlements);
        var current = await harness.Catalogs.GetCatalogAsync();
        var edited = EntitlementCatalog.Create(
            current.Features,
            current.Entitlements,
            current.Products.Select(p => p.Product.ProductId == "trial_only" ? p with { EntitlementKeys = ["pro"] } : p));

        Assert.True(await harness.Catalogs.SaveCatalogAsync(edited, current.Version));

        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "export"));
    }

    [Fact]
    public async Task Rejects_null_arguments()
    {
        var harness = new ServiceHarness();

        await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Service.GetAccessAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Service.HasFeatureAsync(TestData.Alice, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Service.HasEntitlementAsync(TestData.Alice, null!));
    }

    /// <summary>A store that returns whatever the test sets, without a filter.</summary>
    private sealed class UnfilteredStore : InMemoryEntitlementStoreDecorator
    {
        public ActiveGrants Active { get; set; } = new([], []);

        public override Task<ActiveGrants> ListActiveGrantsAsync(EntitlementSubject subject, DateTimeOffset now, CancellationToken ct = default) =>
            Task.FromResult(Active);
    }
}
