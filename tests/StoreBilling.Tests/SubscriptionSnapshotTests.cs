namespace StoreBilling.Tests;

public class SubscriptionSnapshotTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    private static SubscriptionSnapshot Snapshot(SubscriptionStatus status, DateTimeOffset? expiresAt) =>
        new(Store.AppStore, "premium_monthly", "1000000000000001", status, expiresAt, AutoRenews: true, IsSandbox: true);

    [Fact]
    public void Active_before_expiry_grants_access() =>
        Assert.True(Snapshot(SubscriptionStatus.Active, Now.AddDays(1)).GrantsAccess(Now));

    [Fact]
    public void Active_after_expiry_does_not_grant_access() =>
        Assert.False(Snapshot(SubscriptionStatus.Active, Now.AddSeconds(-1)).GrantsAccess(Now));

    [Fact]
    public void Active_at_exact_expiry_does_not_grant_access() =>
        Assert.False(Snapshot(SubscriptionStatus.Active, Now).GrantsAccess(Now));

    [Fact]
    public void Active_without_expiry_grants_access() =>
        Assert.True(Snapshot(SubscriptionStatus.Active, null).GrantsAccess(Now));

    [Fact]
    public void Grace_period_grants_access_after_expiry() =>
        Assert.True(Snapshot(SubscriptionStatus.GracePeriod, Now.AddDays(-1)).GrantsAccess(Now));

    [Theory]
    [InlineData(SubscriptionStatus.OnHold)]
    [InlineData(SubscriptionStatus.Paused)]
    [InlineData(SubscriptionStatus.Expired)]
    [InlineData(SubscriptionStatus.Revoked)]
    [InlineData(SubscriptionStatus.Refunded)]
    public void Other_states_do_not_grant_access(SubscriptionStatus status) =>
        Assert.False(Snapshot(status, Now.AddDays(30)).GrantsAccess(Now));
}
