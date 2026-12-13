using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Service;

/// <summary>The event history through <see cref="IEntitlementService"/>, with the snapshot shape of each store.</summary>
public class SubscriptionEventServiceTests
{
    private static readonly DateTimeOffset Started = TestData.T0.AddDays(-3);

    [Fact]
    public async Task An_app_store_snapshot_fills_the_grant_and_starts_a_chain()
    {
        var harness = new ServiceHarness();
        var snapshot = TestData.AppStoreSnapshot() with { AutoRenews = true, OfferType = OfferType.Introductory, IsFreeTrial = true, StartedAt = Started };

        await harness.Service.ApplyAsync(snapshot, TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var grant = (await harness.Store.FindStoreGrantAsync(Store.AppStore, snapshot.SubscriptionId))!;
        Assert.Equal(snapshot.SubscriptionId, grant.ChainId);
        Assert.True(grant.AutoRenews);
        Assert.Equal(OfferType.Introductory, grant.OfferType);
        Assert.True(grant.IsFreeTrial);
        Assert.Equal(Started, grant.StartedAt);
        var chain = (await Queries(harness).FindSubscriptionChainAsync(Store.AppStore, snapshot.SubscriptionId, TestData.T0))!;
        Assert.True(chain.FirstIsFreeTrial);
        Assert.Equal(Started, chain.StartedAt);
    }

    [Fact]
    public async Task A_refresh_of_an_app_store_cancellation_records_it_under_the_stored_owner()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.AppStoreSnapshot() with { AutoRenews = true }, TestData.Alice, TestData.AliceToken, CancellationToken.None);

        await harness.Service.RefreshAsync(TestData.AppStoreSnapshot(observedAt: TestData.T0.AddHours(2)) with { AutoRenews = false }, CancellationToken.None);

        var events = await Queries(harness).ListSubscriptionEventsAsync(Store.AppStore, "1000000000000001");
        Assert.Equal([SubscriptionEventType.Started, SubscriptionEventType.AutoRenewDisabled], events.Select(e => e.Type));
    }

    [Fact]
    public async Task A_google_upgrade_through_the_service_keeps_the_chain_and_supersedes_the_old_token()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.GoogleSnapshot("test-token-000A", observedAt: TestData.T0) with { AutoRenews = true }, TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.RefreshAsync(
            TestData.GoogleSnapshot("test-token-000B", linkedPurchaseToken: "test-token-000A") with
            {
                AutoRenews = true,
                LineItems = [new LineItem { ProductId = "premium", PlanId = "yearly", ExpiresAt = TestData.T0.AddDays(365) }],
            },
            CancellationToken.None);

        Assert.True(result.SupersededLinked);
        Assert.Equal("test-token-000A", result.Grant!.ChainId);
        var events = await Queries(harness).ListSubscriptionEventsAsync(Store.GooglePlay, "test-token-000A");
        Assert.Equal([SubscriptionEventType.Started, SubscriptionEventType.PlanChanged], events.Select(e => e.Type));
    }

    [Fact]
    public async Task A_stripe_subscription_after_a_cancellation_is_a_new_chain()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(Stripe("sub_0001") with { Status = SubscriptionStatus.Expired }, TestData.Alice, TestData.AliceToken, CancellationToken.None);

        await harness.Service.ApplyAsync(Stripe("sub_0002") with { IsFreeTrial = true }, TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var first = (await Queries(harness).FindSubscriptionChainAsync(Store.Stripe, "sub_0001", TestData.T0))!;
        var second = (await Queries(harness).FindSubscriptionChainAsync(Store.Stripe, "sub_0002", TestData.T0))!;
        Assert.NotNull(first.EndedAt);
        Assert.Null(second.EndedAt);
        Assert.True(second.FirstIsFreeTrial);
    }

    [Fact]
    public async Task A_purchase_records_no_history()
    {
        var harness = new ServiceHarness();

        await harness.Service.ApplyAsync(TestData.PurchaseSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Null((await harness.Store.FindStoreGrantAsync(Store.GooglePlay, "test-token-0001"))!.ChainId);
        Assert.Empty(await Queries(harness).ListSubscriptionEventsAsync(Store.GooglePlay, "test-token-0001"));
    }

    [Fact]
    public async Task A_host_store_without_the_history_gets_the_plain_upsert()
    {
        var store = new InMemoryEntitlementStoreDecorator();
        var harness = new ServiceHarness(store: store);

        var result = await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Null((await store.FindStoreGrantAsync(Store.AppStore, "1000000000000001"))!.ChainId);
        Assert.IsNotAssignableFrom<ISubscriptionEventQueries>(store);
    }

    private static ISubscriptionEventQueries Queries(ServiceHarness harness) => (ISubscriptionEventQueries)harness.Store;

    private static SubscriptionSnapshot Stripe(string id) => new()
    {
        Store = Store.Stripe,
        Environment = StoreEnvironment.Production,
        SubscriptionId = id,
        ProductIds = ["premium_monthly"],
        LineItems = [new LineItem { ProductId = "premium_monthly" }],
        Status = SubscriptionStatus.Active,
        ExpiresAt = TestData.T0.AddDays(30),
        AutoRenews = true,
        AccountToken = TestData.AliceToken,
        ObservedAt = TestData.T0.AddHours(1),
    };
}
