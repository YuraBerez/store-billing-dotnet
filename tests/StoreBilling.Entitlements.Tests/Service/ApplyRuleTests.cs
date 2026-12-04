using Microsoft.Extensions.Logging;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Service;

public class ApplyRuleTests
{
    [Fact]
    public async Task ApplyAsync_stores_an_active_subscription_and_grants_access()
    {
        var harness = new ServiceHarness();
        var snapshot = TestData.AppStoreSnapshot();

        var result = await harness.Service.ApplyAsync(snapshot, TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.Null(result.BindingIssue);
        Assert.False(result.SupersededLinked);
        var grant = Assert.IsType<StoreGrant>(result.Grant);
        Assert.Equal(Store.AppStore, grant.Store);
        Assert.Equal(StoreEnvironment.Production, grant.Environment);
        Assert.Equal(GrantKind.Subscription, grant.Kind);
        Assert.Equal(snapshot.SubscriptionId, grant.StoreKey);
        Assert.Equal(TestData.Alice, grant.Subject);
        Assert.Equal(TestData.AliceToken, grant.AccountToken);
        Assert.Equal("premium_monthly", Assert.Single(grant.Items).ProductId);
        Assert.Equal(SubscriptionStatus.Active, grant.SubscriptionStatus);
        Assert.Null(grant.PurchaseState);
        Assert.Equal(snapshot.ExpiresAt, grant.ExpiresAt);
        Assert.Equal(snapshot.ObservedAt, grant.ObservedAt);
        Assert.Equal(harness.Clock.GetUtcNow(), grant.UpdatedAt);
        Assert.Equal(grant, await harness.Store.FindStoreGrantAsync(Store.AppStore, snapshot.SubscriptionId));
        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
    }

    public static TheoryData<string?, string?, ApplyOutcome> TokenRows() => new()
    {
        // R1: a missing token on either side binds to nobody.
        { null, TestData.AliceToken, ApplyOutcome.AccountTokenMissing },
        { "", TestData.AliceToken, ApplyOutcome.AccountTokenMissing },
        { TestData.AliceToken, null, ApplyOutcome.AccountTokenMissing },
        { TestData.AliceToken, "", ApplyOutcome.AccountTokenMissing },
        { null, null, ApplyOutcome.AccountTokenMissing },

        // R2: two UUIDs compare as Guid values, so the letter case does not matter.
        { TestData.AliceToken, TestData.AliceToken.ToUpperInvariant(), ApplyOutcome.Applied },
        { "{" + TestData.AliceToken + "}", TestData.AliceToken, ApplyOutcome.Applied },
        { TestData.AliceToken, TestData.BobToken, ApplyOutcome.AccountTokenMismatch },

        // Two tokens that are not UUIDs compare ordinal.
        { "cus_0001", "cus_0001", ApplyOutcome.Applied },
        { "cus_0001", "CUS_0001", ApplyOutcome.AccountTokenMismatch },
        { "cus_0001", "cus_0002", ApplyOutcome.AccountTokenMismatch },

        // One UUID and one other value never match.
        { TestData.AliceToken, "cus_0001", ApplyOutcome.AccountTokenMismatch },
        { "cus_0001", TestData.AliceToken, ApplyOutcome.AccountTokenMismatch },
    };

    [Theory]
    [MemberData(nameof(TokenRows))]
    public async Task ApplyAsync_follows_the_account_token_table(string? snapshotToken, string? subjectToken, ApplyOutcome expected)
    {
        var harness = new ServiceHarness();

        var result = await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(accountToken: snapshotToken), TestData.Alice, subjectToken, CancellationToken.None);

        Assert.Equal(expected, result.Outcome);
        if (expected == ApplyOutcome.Applied)
        {
            Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
            return;
        }

        Assert.False(result.Succeeded);
        Assert.Null(result.Grant);
        Assert.Null(await harness.Store.FindStoreGrantAsync(Store.AppStore, "1000000000000001"));
        var log = Assert.Single(harness.Logs.Entries, e => e.EventId.Id == 6001);
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains(expected.ToString(), log.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TestData.AliceToken, log.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TestData.Alice.Id, log.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(TokenRows))]
    public void The_token_rule_is_one_function(string? snapshotToken, string? subjectToken, ApplyOutcome expected)
    {
        var issue = AccountTokens.Check(snapshotToken, subjectToken);

        Assert.Equal(expected == ApplyOutcome.Applied ? null : expected, issue);
    }

    [Fact]
    public async Task Without_RequireAccountToken_the_token_is_not_checked_but_the_owner_still_is()
    {
        var harness = new ServiceHarness(configure: o => o.RequireAccountToken = false);

        var alice = await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(accountToken: null), TestData.Alice, null, CancellationToken.None);
        var bob = await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(accountToken: null, observedAt: TestData.T0.AddHours(2)), TestData.Bob, null, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, alice.Outcome);
        Assert.Equal(ApplyOutcome.BoundToOtherSubject, bob.Outcome);
        Assert.Null(bob.Grant);
        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Bob, "offline_maps"));
    }

    [Fact]
    public async Task ApplyAsync_keeps_one_purchase_for_one_subject()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        // Bob sends the same receipt with a token that matches his own.
        var result = await harness.Service.ApplyAsync(
            TestData.AppStoreSnapshot(accountToken: TestData.BobToken, observedAt: TestData.T0.AddHours(2)), TestData.Bob, TestData.BobToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.BoundToOtherSubject, result.Outcome);
        Assert.Contains(harness.Logs.Entries, e => e.EventId.Id == 6001 && e.Level == LogLevel.Warning);
        var stored = await harness.Store.FindStoreGrantAsync(Store.AppStore, "1000000000000001");
        Assert.Equal(TestData.Alice, stored!.Subject);
        Assert.Equal(TestData.T0.AddHours(1), stored.ObservedAt);
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Bob, "offline_maps"));
    }

    [Fact]
    public async Task ApplyAsync_rejects_an_environment_that_is_not_accepted()
    {
        var harness = new ServiceHarness(configure: o => o.AcceptedEnvironments = StoreEnvironments.Production);

        var result = await harness.Service.ApplyAsync(
            TestData.AppStoreSnapshot() with { Environment = StoreEnvironment.Sandbox }, TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.EnvironmentNotAccepted, result.Outcome);
        Assert.Null(await harness.Store.FindStoreGrantAsync(Store.AppStore, "1000000000000001"));
    }

    [Fact]
    public async Task ApplyAsync_uses_ProductIds_when_the_snapshot_has_no_line_items()
    {
        var harness = new ServiceHarness();
        var snapshot = TestData.AppStoreSnapshot() with { LineItems = [], ProductIds = ["premium_monthly", "other_product"] };

        var result = await harness.Service.ApplyAsync(snapshot, TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(["premium_monthly", "other_product"], result.Grant!.Items.Select(i => i.ProductId));
        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
    }

    [Fact]
    public async Task ApplyAsync_grants_from_the_line_items_with_their_plan()
    {
        var harness = new ServiceHarness();
        var snapshot = TestData.GoogleSnapshot("test-token-0101") with
        {
            LineItems = [new LineItem { ProductId = "premium", PlanId = "yearly" }],
        };

        await harness.Service.ApplyAsync(snapshot, TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "export"));
    }

    [Fact]
    public async Task ApplyAsync_stores_a_pending_first_snapshot_without_access()
    {
        var harness = new ServiceHarness();

        var result = await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(SubscriptionStatus.Pending), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
    }

    [Fact]
    public async Task ApplyAsync_uses_now_when_the_snapshot_has_no_ObservedAt()
    {
        var harness = new ServiceHarness();

        var result = await harness.Service.ApplyAsync(TestData.AppStoreSnapshot() with { ObservedAt = null }, TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(harness.Clock.GetUtcNow(), result.Grant!.ObservedAt);
        Assert.Contains(harness.Logs.Entries, e => e.EventId.Id == 6004 && e.Level == LogLevel.Debug);
    }

    [Fact]
    public async Task ApplyAsync_stores_a_purchase_under_its_purchase_token()
    {
        var harness = new ServiceHarness();

        var result = await harness.Service.ApplyAsync(TestData.PurchaseSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        var grant = result.Grant!;
        Assert.Equal(GrantKind.Purchase, grant.Kind);
        Assert.Equal("test-token-0001", grant.StoreKey);
        Assert.Equal(PurchaseState.Purchased, grant.PurchaseState);
        Assert.Null(grant.SubscriptionStatus);
        Assert.Null(grant.ExpiresAt);
        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "no_ads"));
    }

    [Fact]
    public async Task ApplyAsync_keys_a_purchase_without_a_token_by_its_transaction()
    {
        var harness = new ServiceHarness();

        var result = await harness.Service.ApplyAsync(TestData.PurchaseSnapshot(purchaseToken: null), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal("GPA.0000-0000-0000-00001", result.Grant!.StoreKey);
    }

    [Fact]
    public async Task ApplyAsync_rejects_a_purchase_without_a_key()
    {
        var harness = new ServiceHarness();

        var result = await harness.Service.ApplyAsync(TestData.PurchaseSnapshot(purchaseToken: null, transactionId: ""), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.MissingStoreKey, result.Outcome);
        Assert.Null(result.Grant);
        Assert.Contains(harness.Logs.Entries, e => e.EventId.Id == 6001);
    }

    [Theory]
    [InlineData(PurchaseState.Pending)]
    [InlineData(PurchaseState.Canceled)]
    [InlineData(PurchaseState.Refunded)]
    [InlineData(PurchaseState.Unknown)]
    public async Task Only_a_purchased_purchase_grants(PurchaseState state)
    {
        var harness = new ServiceHarness();

        await harness.Service.ApplyAsync(TestData.PurchaseSnapshot(state), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.False(await harness.Service.HasFeatureAsync(TestData.Alice, "no_ads"));
    }

    [Fact]
    public async Task ApplyAsync_rejects_bad_arguments()
    {
        var harness = new ServiceHarness();

        await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Service.ApplyAsync((SubscriptionSnapshot)null!, TestData.Alice, TestData.AliceToken, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Service.ApplyAsync((PurchaseSnapshot)null!, TestData.Alice, TestData.AliceToken, CancellationToken.None));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => harness.Service.ApplyAsync(TestData.AppStoreSnapshot(), null!, TestData.AliceToken, CancellationToken.None));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => harness.Service.ApplyAsync(TestData.PurchaseSnapshot(), new EntitlementSubject("user", " "), TestData.AliceToken, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Service.RefreshAsync((SubscriptionSnapshot)null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Service.RefreshAsync((PurchaseSnapshot)null!, CancellationToken.None));
    }

    public static TheoryData<SubscriptionStatus, string> RemovalRows()
    {
        var rows = new TheoryData<SubscriptionStatus, string>();
        foreach (var status in new[] { SubscriptionStatus.Refunded, SubscriptionStatus.Revoked, SubscriptionStatus.Expired })
        {
            foreach (var problem in new[] { "missing-token", "other-token", "other-subject" })
            {
                rows.Add(status, problem);
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(RemovalRows))]
    public async Task A_snapshot_that_removes_access_lands_under_the_stored_owner(SubscriptionStatus status, string problem)
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);
        var later = TestData.T0.AddHours(2);
        var (snapshot, subject, subjectToken, issue) = problem switch
        {
            "missing-token" => (TestData.AppStoreSnapshot(status, accountToken: null, observedAt: later), TestData.Alice, TestData.AliceToken, ApplyOutcome.AccountTokenMissing),
            "other-token" => (TestData.AppStoreSnapshot(status, accountToken: TestData.BobToken, observedAt: later), TestData.Alice, TestData.AliceToken, ApplyOutcome.AccountTokenMismatch),
            _ => (TestData.AppStoreSnapshot(status, accountToken: TestData.BobToken, observedAt: later), TestData.Bob, TestData.BobToken, ApplyOutcome.BoundToOtherSubject),
        };

        var result = await harness.Service.ApplyAsync(snapshot, subject, subjectToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Equal(issue, result.BindingIssue);
        if (issue == ApplyOutcome.BoundToOtherSubject)
        {
            Assert.Null(result.Grant); // the owner's grant is never returned to another subject
        }
        else
        {
            Assert.Equal(TestData.Alice, result.Grant!.Subject);
        }

        var stored = (await harness.Store.FindStoreGrantAsync(Store.AppStore, "1000000000000001"))!;
        Assert.Equal(TestData.Alice, stored.Subject);
        Assert.Equal(status, stored.SubscriptionStatus);
        Assert.Equal(TestData.AliceToken, stored.AccountToken); // a token that failed the check is not kept
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Bob, "offline_maps"));
        var log = Assert.Single(harness.Logs.Entries, e => e.EventId.Id == 6003);
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains(issue.ToString(), log.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(harness.Logs.Entries, e => e.EventId.Id == 6001);
    }

    [Fact]
    public async Task A_stale_removal_from_another_subject_is_BoundToOtherSubject_without_a_grant()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(observedAt: TestData.T0.AddHours(2)), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.ApplyAsync(
            TestData.AppStoreSnapshot(SubscriptionStatus.Expired, accountToken: TestData.BobToken, observedAt: TestData.T0.AddHours(1)),
            TestData.Bob,
            TestData.BobToken,
            CancellationToken.None);

        Assert.Equal(ApplyOutcome.BoundToOtherSubject, result.Outcome);
        Assert.False(result.Succeeded);
        Assert.Null(result.Grant);
        Assert.Contains(harness.Logs.Entries, e => e.EventId.Id == 6001);
        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
    }

    [Theory]
    [InlineData(PurchaseState.Refunded)]
    [InlineData(PurchaseState.Canceled)]
    public async Task A_purchase_removal_lands_with_a_missing_token(PurchaseState state)
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.PurchaseSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.ApplyAsync(
            TestData.PurchaseSnapshot(state, accountToken: null, observedAt: TestData.T0.AddHours(2)), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Equal(ApplyOutcome.AccountTokenMissing, result.BindingIssue);
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Alice, "no_ads"));
    }

    [Fact]
    public async Task A_removal_lands_even_from_an_environment_that_is_no_longer_accepted()
    {
        var store = new InMemoryEntitlementStore();
        await new ServiceHarness(store: store).Service.ApplyAsync(TestData.AppStoreSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);
        var harness = new ServiceHarness(store: store, configure: o => o.AcceptedEnvironments = StoreEnvironments.Sandbox);

        var result = await harness.Service.ApplyAsync(
            TestData.AppStoreSnapshot(SubscriptionStatus.Refunded, observedAt: TestData.T0.AddHours(2)), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Null(result.BindingIssue);
        Assert.DoesNotContain(harness.Logs.Entries, e => e.EventId.Id == 6003);
    }

    [Fact]
    public async Task A_clean_removal_has_no_binding_issue()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.ApplyAsync(
            TestData.AppStoreSnapshot(SubscriptionStatus.Refunded, observedAt: TestData.T0.AddHours(2)), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Null(result.BindingIssue);
        Assert.DoesNotContain(harness.Logs.Entries, e => e.EventId.Id is 6001 or 6003);
    }

    [Fact]
    public async Task A_stale_removal_is_not_stored_and_has_no_binding_issue()
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.ApplyAsync(
            TestData.AppStoreSnapshot(SubscriptionStatus.Refunded, accountToken: null, observedAt: TestData.T0), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Stale, result.Outcome);
        Assert.Null(result.BindingIssue);
        Assert.Equal(SubscriptionStatus.Active, result.Grant!.SubscriptionStatus);
        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
    }

    [Theory]
    [InlineData(null, ApplyOutcome.AccountTokenMissing)]
    [InlineData(TestData.BobToken, ApplyOutcome.AccountTokenMismatch)]
    public async Task A_granting_snapshot_with_a_token_problem_is_still_rejected(string? token, ApplyOutcome expected)
    {
        var harness = new ServiceHarness();
        await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(SubscriptionStatus.Expired), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        var result = await harness.Service.ApplyAsync(
            TestData.AppStoreSnapshot(accountToken: token, observedAt: TestData.T0.AddHours(2)), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(SubscriptionStatus.Expired, (await harness.Store.FindStoreGrantAsync(Store.AppStore, "1000000000000001"))!.SubscriptionStatus);
        Assert.False(await harness.Service.HasFeatureAsync(TestData.Alice, "offline_maps"));
    }

    [Fact]
    public async Task A_removal_without_a_stored_grant_goes_through_the_binding_checks()
    {
        var harness = new ServiceHarness();

        var result = await harness.Service.ApplyAsync(TestData.AppStoreSnapshot(SubscriptionStatus.Refunded, accountToken: null), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.AccountTokenMissing, result.Outcome);
        Assert.Null(await harness.Store.FindStoreGrantAsync(Store.AppStore, "1000000000000001"));
    }
}
