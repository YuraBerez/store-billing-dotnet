using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Service;

public class ApplyOrderingTests
{
    [Fact]
    public async Task An_older_snapshot_is_stale_and_changes_nothing()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(observedAt: TestData.T0.AddHours(2)), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.ApplyAsync(
            TestData.AppStoreSnapshot(SubscriptionStatus.Expired, observedAt: TestData.T0.AddHours(1)), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Stale, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.Equal(SubscriptionStatus.Active, result.Grant!.SubscriptionStatus);
        Assert.Equal(TestData.T0.AddHours(2), result.Grant.ObservedAt);
        Assert.DoesNotContain(harness.Logs.Entries, e => e.EventId.Id == 6001);
    }

    [Fact]
    public async Task An_equal_ObservedAt_is_stale()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(SubscriptionStatus.OnHold), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Stale, result.Outcome);
        Assert.Equal(SubscriptionStatus.Active, result.Grant!.SubscriptionStatus);
    }

    [Fact]
    public async Task A_newer_snapshot_replaces_the_stored_one()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.ApplyAsync(
            TestData.AppStoreSnapshot(SubscriptionStatus.GracePeriod, observedAt: TestData.T0.AddHours(3)) with { GracePeriodEndsAt = TestData.T0.AddDays(40) },
            TestData.Alice,
            TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Equal(SubscriptionStatus.GracePeriod, result.Grant!.SubscriptionStatus);
        Assert.Equal(TestData.T0.AddDays(40), result.Grant.GracePeriodEndsAt);
    }

    [Fact]
    public async Task Parallel_applies_in_any_order_end_with_the_newest_snapshot()
    {
        var store = new InMemoryEntitlementStore();
        var statuses = new[] { SubscriptionStatus.Active, SubscriptionStatus.GracePeriod, SubscriptionStatus.OnHold, SubscriptionStatus.Expired };
        var snapshots = Enumerable.Range(1, 50)
            .Select(i => TestData.AppStoreSnapshot(statuses[i % statuses.Length], observedAt: TestData.T0.AddMinutes(i)))
            .ToArray();
        var newest = snapshots[^1];
        Random.Shared.Shuffle(snapshots);

        var results = await Task.WhenAll(snapshots.Select(s => Task.Run(() =>
            new ServiceHarness(store: store).Service.ApplyAsync(s, TestData.Alice, TestData.AliceToken, CancellationToken.None))));

        Assert.All(results, r => Assert.True(r.Succeeded));
        var stored = await store.FindStoreGrantAsync(Store.AppStore, newest.SubscriptionId);
        Assert.Equal(newest.ObservedAt, stored!.ObservedAt);
        Assert.Equal(newest.Status, stored.SubscriptionStatus);
    }
}
