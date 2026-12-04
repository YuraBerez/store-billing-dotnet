using Microsoft.Extensions.Logging;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Service;

/// <summary>Google Play upgrades, downgrades and resubscriptions: token A is replaced by a linked token.</summary>
public class SupersedeTests
{
    private const string TokenA = "test-token-000A";
    private const string TokenB = "test-token-000B";
    private const string TokenC = "test-token-000C";

    private static async Task<ServiceHarness> WithOldPurchaseAsync()
    {
        var harness = new ServiceHarness();
        var result = await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenA, observedAt: TestData.T0), TestData.Alice, TestData.AliceToken, CancellationToken.None);
        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        return harness;
    }

    private static async Task<StoreGrant> FindAsync(ServiceHarness harness, string token) =>
        (await harness.Store.FindStoreGrantAsync(Store.GooglePlay, token))!;

    [Fact]
    public async Task A_paid_replacement_supersedes_the_linked_purchase()
    {
        var harness = await WithOldPurchaseAsync();

        var result = await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenB, linkedPurchaseToken: TokenA), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.True(result.SupersededLinked);
        Assert.Equal(TokenA, result.Grant!.LinkedStoreKey);
        Assert.Equal(TokenB, (await FindAsync(harness, TokenA)).SupersededBy);
        var access = await harness.Service.GetAccessAsync(TestData.Alice);
        Assert.Equal(TokenB, Assert.Single(Assert.Single(access.Entitlements).StoreSources).StoreKey);
        var log = Assert.Single(harness.Logs.Entries, e => e.EventId.Id == 6002);
        Assert.Equal(LogLevel.Information, log.Level);
        Assert.DoesNotContain(TokenA, log.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TokenB, log.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SubscriptionStatus.Pending)]
    [InlineData(SubscriptionStatus.OnHold)]
    [InlineData(SubscriptionStatus.Paused)]
    [InlineData(SubscriptionStatus.Expired)]
    public async Task A_replacement_that_gives_no_access_does_not_supersede(SubscriptionStatus status)
    {
        var harness = await WithOldPurchaseAsync();

        var result = await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenB, status, TokenA), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.False(result.SupersededLinked);
        Assert.Null((await FindAsync(harness, TokenA)).SupersededBy);
        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
        Assert.DoesNotContain(harness.Logs.Entries, e => e.EventId.Id == 6002);
    }

    [Fact]
    public async Task Pending_then_active_supersedes_on_the_later_apply()
    {
        var harness = await WithOldPurchaseAsync();
        await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenB, SubscriptionStatus.Pending, TokenA), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.ApplyAsync(
            TestData.GoogleSnapshot(TokenB, linkedPurchaseToken: TokenA, observedAt: TestData.T0.AddHours(2)), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.True(result.SupersededLinked);
        Assert.Equal(TokenB, (await FindAsync(harness, TokenA)).SupersededBy);
    }

    [Fact]
    public async Task A_stale_apply_of_a_paid_replacement_retries_the_supersede()
    {
        var harness = await WithOldPurchaseAsync();

        // The replacement is stored as paid, but the supersede did not run (for example, the process stopped).
        var paid = TestData.GoogleSnapshot(TokenB, linkedPurchaseToken: TokenA, observedAt: TestData.T0.AddHours(2));
        await harness.Store.UpsertStoreGrantAsync(new StoreGrant
        {
            Store = Store.GooglePlay,
            Environment = StoreEnvironment.Production,
            Kind = GrantKind.Subscription,
            StoreKey = TokenB,
            Subject = TestData.Alice,
            AccountToken = TestData.AliceToken,
            Items = paid.LineItems,
            SubscriptionStatus = SubscriptionStatus.Active,
            ExpiresAt = paid.ExpiresAt,
            LinkedStoreKey = TokenA,
            ObservedAt = paid.ObservedAt!.Value,
            UpdatedAt = paid.ObservedAt.Value,
        });

        var result = await harness.Service.ApplyAsync(paid with { ObservedAt = TestData.T0.AddHours(1) }, TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Stale, result.Outcome);
        Assert.True(result.SupersededLinked);
        Assert.Equal(TokenB, (await FindAsync(harness, TokenA)).SupersededBy);
    }

    [Fact]
    public async Task A_second_apply_does_not_supersede_again()
    {
        var harness = await WithOldPurchaseAsync();
        await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenB, linkedPurchaseToken: TokenA), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.ApplyAsync(
            TestData.GoogleSnapshot(TokenB, linkedPurchaseToken: TokenA, observedAt: TestData.T0.AddHours(2)), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.False(result.SupersededLinked);
        Assert.Single(harness.Logs.Entries, e => e.EventId.Id == 6002);
    }

    [Fact]
    public async Task Pending_then_cancelled_then_a_new_paid_token_supersedes_only_then()
    {
        var harness = await WithOldPurchaseAsync();

        // B: an upgrade with a slow payment method.
        await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenB, SubscriptionStatus.Pending, TokenA, TestData.T0.AddHours(1)), TestData.Alice, TestData.AliceToken, CancellationToken.None);
        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));

        // The payment is cancelled: B expires. A still gives access.
        await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenB, SubscriptionStatus.Expired, TokenA, TestData.T0.AddHours(2)), TestData.Alice, TestData.AliceToken, CancellationToken.None);
        Assert.Null((await FindAsync(harness, TokenA)).SupersededBy);
        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));

        // The user buys again: C is paid and replaces A.
        var paid = await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenC, linkedPurchaseToken: TokenA, observedAt: TestData.T0.AddHours(3)), TestData.Alice, TestData.AliceToken, CancellationToken.None);
        Assert.True(paid.SupersededLinked);
        Assert.Equal(TokenC, (await FindAsync(harness, TokenA)).SupersededBy);

        // A late snapshot of B changes nothing for A.
        await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenB, SubscriptionStatus.Expired, TokenA, TestData.T0.AddHours(4)), TestData.Alice, TestData.AliceToken, CancellationToken.None);
        Assert.Equal(TokenC, (await FindAsync(harness, TokenA)).SupersededBy);
        var access = await harness.Service.GetAccessAsync(TestData.Alice);
        Assert.Equal(TokenC, Assert.Single(Assert.Single(access.Entitlements).StoreSources).StoreKey);
    }

    [Fact]
    public async Task A_late_snapshot_of_the_old_purchase_keeps_SupersededBy()
    {
        var harness = await WithOldPurchaseAsync();
        await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenB, linkedPurchaseToken: TokenA), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var late = await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenA, observedAt: TestData.T0.AddHours(5)), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, late.Outcome);
        Assert.Equal(TokenB, late.Grant!.SupersededBy);
        Assert.False(late.Grant.GrantsAccess(harness.Clock.GetUtcNow()));
    }

    [Fact]
    public async Task A_missing_linked_purchase_or_a_self_link_is_ignored()
    {
        var harness = new ServiceHarness();

        var missing = await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenB, linkedPurchaseToken: TokenA), TestData.Alice, TestData.AliceToken, CancellationToken.None);
        var self = await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenC, linkedPurchaseToken: TokenC), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, missing.Outcome);
        Assert.False(missing.SupersededLinked);
        Assert.False(self.SupersededLinked);
        Assert.Null(self.Grant!.SupersededBy);
    }
}
