using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Grants;

public class StoreGrantTests
{
    public static TheoryData<SubscriptionStatus, int, bool> SubscriptionCases()
    {
        // Offset of now from the end time (ExpiresAt for Active, GracePeriodEndsAt for GracePeriod), in seconds.
        var data = new TheoryData<SubscriptionStatus, int, bool>();
        foreach (var status in Enum.GetValues<SubscriptionStatus>())
        {
            foreach (var offset in new[] { -1, 0, 1 })
            {
                foreach (var hasEnd in new[] { true, false })
                {
                    data.Add(status, offset, hasEnd);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SubscriptionCases))]
    public void Subscription_access_agrees_with_the_core_rule_and_the_store_filter(SubscriptionStatus status, int offsetSeconds, bool hasEnd)
    {
        var end = TestData.T0;
        var now = end.AddSeconds(offsetSeconds);
        DateTimeOffset? endOrNull = hasEnd ? end : null;
        var snapshot = new SubscriptionSnapshot
        {
            Store = Store.AppStore,
            Environment = StoreEnvironment.Production,
            SubscriptionId = "1000000000000001",
            ProductIds = ["premium_monthly"],
            Status = status,
            ExpiresAt = endOrNull,
            GracePeriodEndsAt = endOrNull,
        };
        var grant = TestData.Subscription() with { SubscriptionStatus = status, ExpiresAt = endOrNull, GracePeriodEndsAt = endOrNull };

        var expected = snapshot.GrantsAccess(now);

        Assert.Equal(expected, grant.GrantsAccess(now));
        Assert.Equal(expected, AccessRules.SubscriptionGrantsAccess(status, endOrNull, endOrNull, now));
        Assert.Equal(expected, status is SubscriptionStatus.Active or SubscriptionStatus.GracePeriod && (!hasEnd || offsetSeconds < 0));
    }

    [Theory]
    [InlineData(PurchaseState.Purchased, true)]
    [InlineData(PurchaseState.Pending, false)]
    [InlineData(PurchaseState.Canceled, false)]
    [InlineData(PurchaseState.Refunded, false)]
    [InlineData(PurchaseState.Unknown, false)]
    public void Purchase_access_agrees_with_the_core_rule(PurchaseState state, bool expected)
    {
        var grant = TestData.Purchase() with { PurchaseState = state };
        var snapshot = new PurchaseSnapshot { Store = Store.GooglePlay, Environment = StoreEnvironment.Production, LineItems = [], State = state };

        Assert.Equal(expected, grant.GrantsAccess(TestData.T0));
        Assert.Equal(snapshot.GrantsAccess(), grant.GrantsAccess(TestData.T0));
    }

    [Fact]
    public void Missing_state_gives_no_access()
    {
        Assert.False((TestData.Subscription() with { SubscriptionStatus = null }).GrantsAccess(TestData.T0));
        Assert.False((TestData.Purchase() with { PurchaseState = null }).GrantsAccess(TestData.T0));
    }

    [Fact]
    public void Superseded_grant_gives_no_access()
    {
        Assert.True(TestData.Subscription().GrantsAccess(TestData.T0));
        Assert.False((TestData.Subscription() with { SupersededBy = "1000000000000002" }).GrantsAccess(TestData.T0));
        Assert.False((TestData.Purchase() with { SupersededBy = "test-token-0002" }).GrantsAccess(TestData.T0));
    }

    [Fact]
    public void ToString_hides_google_play_tokens_and_the_account_token()
    {
        var grant = TestData.Subscription() with
        {
            Store = Store.GooglePlay,
            StoreKey = "test-token-0001",
            LinkedStoreKey = "test-token-0000",
            SupersededBy = "test-token-0002",
        };

        var text = grant.ToString();

        Assert.DoesNotContain("test-token", text, StringComparison.Ordinal);
        Assert.DoesNotContain(grant.AccountToken!, text, StringComparison.Ordinal);
        Assert.Contains("GooglePlay", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ToString_shows_an_app_store_transaction_id()
    {
        var text = TestData.Subscription().ToString();

        Assert.Contains("1000000000000001", text, StringComparison.Ordinal);
        Assert.DoesNotContain(TestData.Subscription().AccountToken!, text, StringComparison.Ordinal);
    }
}
