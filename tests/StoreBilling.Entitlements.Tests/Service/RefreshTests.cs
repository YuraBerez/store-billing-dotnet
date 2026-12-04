using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Service;

public class RefreshTests
{
    private const string TokenA = "test-token-000A";
    private const string TokenB = "test-token-000B";

    [Fact]
    public async Task RefreshAsync_updates_a_stored_grant_under_its_subject()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.RefreshAsync(TestData.AppStoreSnapshot(SubscriptionStatus.Expired, observedAt: TestData.T0.AddHours(2)), CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Equal(TestData.Alice, result.Grant!.Subject);
        Assert.Equal(SubscriptionStatus.Expired, result.Grant.SubscriptionStatus);
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
    }

    [Fact]
    public async Task RefreshAsync_renews_a_stored_grant_with_the_same_token()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(SubscriptionStatus.Expired), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.RefreshAsync(
            TestData.AppStoreSnapshot(accountToken: TestData.AliceToken.ToUpperInvariant(), observedAt: TestData.T0.AddHours(2)), CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
    }

    [Fact]
    public async Task RefreshAsync_rejects_a_granting_snapshot_with_another_token()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(SubscriptionStatus.Expired), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.RefreshAsync(TestData.AppStoreSnapshot(accountToken: TestData.BobToken, observedAt: TestData.T0.AddHours(2)), CancellationToken.None);

        Assert.Equal(ApplyOutcome.AccountTokenMismatch, result.Outcome);
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
    }

    [Theory]
    [InlineData(SubscriptionStatus.Refunded, null, ApplyOutcome.AccountTokenMissing)]
    [InlineData(SubscriptionStatus.Revoked, TestData.BobToken, ApplyOutcome.AccountTokenMismatch)]
    public async Task RefreshAsync_stores_a_removal_with_a_token_problem(SubscriptionStatus status, string? token, ApplyOutcome issue)
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.RefreshAsync(TestData.AppStoreSnapshot(status, accountToken: token, observedAt: TestData.T0.AddHours(2)), CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Equal(issue, result.BindingIssue);
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
        Assert.Contains(harness.Logs.Entries, e => e.EventId.Id == 6003);
    }

    [Theory]
    [InlineData(true, ApplyOutcome.AccountTokenMissing)]
    [InlineData(false, ApplyOutcome.Applied)]
    public async Task RefreshAsync_with_both_tokens_null_passes_only_without_RequireAccountToken(bool require, ApplyOutcome expected)
    {
        var store = new InMemoryEntitlementStore();
        var noTokens = new ServiceHarness(store: store, configure: o => o.RequireAccountToken = false);
        await noTokens.Service.ApplyAsync(TestData.AppStoreSnapshot(SubscriptionStatus.Expired, accountToken: null), TestData.Alice, null, CancellationToken.None);
        var harness = new ServiceHarness(store: store, configure: o => o.RequireAccountToken = require);

        var result = await harness.Service.RefreshAsync(TestData.AppStoreSnapshot(accountToken: null, observedAt: TestData.T0.AddHours(2)), CancellationToken.None);

        Assert.Equal(expected, result.Outcome);
    }

    [Fact]
    public async Task RefreshAsync_binds_a_new_token_to_the_owner_of_the_linked_purchase()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenA, observedAt: TestData.T0), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.RefreshAsync(TestData.GoogleSnapshot(TokenB, linkedPurchaseToken: TokenA), CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Equal(TestData.Alice, result.Grant!.Subject);
        Assert.True(result.SupersededLinked);
        Assert.Equal(TokenB, (await harness.Store.FindStoreGrantAsync(Store.GooglePlay, TokenA))!.SupersededBy);
    }

    [Fact]
    public async Task RefreshAsync_does_not_supersede_for_an_unpaid_linked_token_and_retries_later()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenA, observedAt: TestData.T0), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var pending = await harness.Service.RefreshAsync(TestData.GoogleSnapshot(TokenB, SubscriptionStatus.Pending, TokenA), CancellationToken.None);
        var paid = await harness.Service.RefreshAsync(TestData.GoogleSnapshot(TokenB, linkedPurchaseToken: TokenA, observedAt: TestData.T0.AddHours(2)), CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, pending.Outcome);
        Assert.False(pending.SupersededLinked);
        Assert.True(paid.SupersededLinked);
    }

    [Fact]
    public async Task RefreshAsync_checks_the_token_of_the_linked_purchase()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.GoogleSnapshot(TokenA, observedAt: TestData.T0), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.RefreshAsync(TestData.GoogleSnapshot(TokenB, linkedPurchaseToken: TokenA, accountToken: TestData.BobToken), CancellationToken.None);

        Assert.Equal(ApplyOutcome.AccountTokenMismatch, result.Outcome);
        Assert.Null(await harness.Store.FindStoreGrantAsync(Store.GooglePlay, TokenB));
        Assert.Null((await harness.Store.FindStoreGrantAsync(Store.GooglePlay, TokenA))!.SupersededBy);
    }

    [Fact]
    public async Task RefreshAsync_without_a_stored_or_linked_grant_is_not_bound()
    {
        var harness = new ServiceHarness();

        var noLink = await harness.Service.RefreshAsync(TestData.GoogleSnapshot(TokenB), CancellationToken.None);
        var unknownLink = await harness.Service.RefreshAsync(TestData.GoogleSnapshot(TokenB, linkedPurchaseToken: TokenA), CancellationToken.None);
        var purchase = await harness.Service.RefreshAsync(TestData.PurchaseSnapshot(), CancellationToken.None);

        Assert.Equal(ApplyOutcome.NotBound, noLink.Outcome);
        Assert.Equal(ApplyOutcome.NotBound, unknownLink.Outcome);
        Assert.Equal(ApplyOutcome.NotBound, purchase.Outcome);
        Assert.Null(noLink.Grant);
        Assert.Equal(3, harness.Logs.Entries.Count(e => e.EventId.Id == 6001));
    }

    [Fact]
    public async Task RefreshAsync_applies_a_purchase_refund()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.PurchaseSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.RefreshAsync(TestData.PurchaseSnapshot(PurchaseState.Refunded, observedAt: TestData.T0.AddHours(2)), CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Alice, "no_ads"));
    }

    [Fact]
    public async Task RefreshAsync_rejects_a_purchase_without_a_key()
    {
        var harness = new ServiceHarness();

        var result = await harness.Service.RefreshAsync(TestData.PurchaseSnapshot(purchaseToken: null, transactionId: null), CancellationToken.None);

        Assert.Equal(ApplyOutcome.MissingStoreKey, result.Outcome);
    }
}
