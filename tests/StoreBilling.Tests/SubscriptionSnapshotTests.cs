namespace StoreBilling.Tests;

public class SubscriptionSnapshotTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    private static SubscriptionSnapshot Snapshot(
        SubscriptionStatus status, DateTimeOffset? expiresAt = null, DateTimeOffset? graceEndsAt = null) => new()
        {
            Store = Store.AppStore,
            Environment = StoreEnvironment.Sandbox,
            SubscriptionId = "1000000000000001",
            ProductIds = ["premium_monthly"],
            Status = status,
            ExpiresAt = expiresAt,
            GracePeriodEndsAt = graceEndsAt,
            AutoRenews = true,
        };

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
        Assert.True(Snapshot(SubscriptionStatus.Active).GrantsAccess(Now));

    [Fact]
    public void Grace_period_grants_access_until_it_ends() =>
        Assert.True(Snapshot(SubscriptionStatus.GracePeriod, Now.AddDays(-1), Now.AddDays(2)).GrantsAccess(Now));

    [Fact]
    public void Grace_period_does_not_grant_access_after_it_ends() =>
        Assert.False(Snapshot(SubscriptionStatus.GracePeriod, Now.AddDays(-5), Now.AddSeconds(-1)).GrantsAccess(Now));

    [Fact]
    public void Acknowledged_by_default() =>
        Assert.True(Snapshot(SubscriptionStatus.Active).IsAcknowledged);

    [Theory]
    [InlineData(SubscriptionStatus.Unknown)]
    [InlineData(SubscriptionStatus.Pending)]
    [InlineData(SubscriptionStatus.OnHold)]
    [InlineData(SubscriptionStatus.Paused)]
    [InlineData(SubscriptionStatus.Expired)]
    [InlineData(SubscriptionStatus.Revoked)]
    [InlineData(SubscriptionStatus.Refunded)]
    public void Other_states_do_not_grant_access(SubscriptionStatus status) =>
        Assert.False(Snapshot(status, Now.AddDays(30)).GrantsAccess(Now));

    [Fact]
    public void Construction_without_the_new_members_gives_empty_line_items_and_no_observed_time()
    {
        var snapshot = Snapshot(SubscriptionStatus.Active);

        Assert.Empty(snapshot.LineItems);
        Assert.Null(snapshot.ObservedAt);
    }

    [Fact]
    public void Equality_includes_the_observed_time()
    {
        var first = Snapshot(SubscriptionStatus.Active, Now.AddDays(1)) with { ObservedAt = Now };

        Assert.Equal(first, first with { ObservedAt = Now });
        Assert.NotEqual(first, first with { ObservedAt = Now.AddSeconds(1) });
    }
}
