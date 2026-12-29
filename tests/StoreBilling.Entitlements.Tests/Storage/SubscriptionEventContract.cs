using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Storage;

/// <summary>
/// The subscription event history that every store with <see cref="ISubscriptionEventQueries"/> must
/// record through <see cref="IEntitlementStore.ApplyStoreGrantAsync"/>. The in-memory store and each EF
/// Core provider run it. Times that must differ are at least one microsecond apart.
/// </summary>
public abstract class SubscriptionEventContract
{
    private const string Key = "1000000000000001";
    private const string OldToken = "test-token-old-0001";
    private const string NewToken = "test-token-new-0002";
    private static readonly DateTimeOffset Start = TestData.T0.AddDays(-2);
    private static readonly DateTimeOffset End = TestData.T0.AddDays(30);

    /// <summary>Creates an empty store that also implements <see cref="ISubscriptionEventQueries"/>.</summary>
    protected abstract Task<IEntitlementStore> CreateStoreAsync();

    [Fact]
    public async Task A_first_snapshot_starts_a_chain_with_its_first_offer()
    {
        var store = await CreateStoreAsync();

        var result = await store.ApplyStoreGrantAsync(AppStore() with { OfferType = OfferType.Introductory, IsFreeTrial = true });

        Assert.Equal(StoreGrantWriteResult.Inserted, result);
        Assert.Equal(Key, (await store.FindStoreGrantAsync(Store.AppStore, Key))!.ChainId);
        var started = Assert.Single(await Events(store, Key));
        Assert.Equal(SubscriptionEventType.Started, started.Type);
        Assert.Equal(Start, started.OccurredAt);
        Assert.Equal(TestData.T0, started.ObservedAt);
        Assert.True(started.IsFreeTrial);
        Assert.Equal("premium_monthly", started.ProductId);
        var chain = await Chain(store, Key);
        Assert.Equal(Start, chain.StartedAt);
        Assert.Equal(OfferType.Introductory, chain.FirstOfferType);
        Assert.True(chain.FirstIsFreeTrial);
        Assert.Equal(Key, chain.HeadStoreKey);
        Assert.Null(chain.EndedAt);
        Assert.False(chain.IsLegacy);
        Assert.Equal(Start, chain.LastEventAt);
    }

    [Fact]
    public async Task A_redelivery_and_a_newer_snapshot_of_the_same_state_record_nothing()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(AppStore());

        Assert.Equal(StoreGrantWriteResult.Stale, await store.ApplyStoreGrantAsync(AppStore()));
        Assert.Equal(StoreGrantWriteResult.Updated, await store.ApplyStoreGrantAsync(AppStore(1)));

        Assert.Single(await Events(store, Key));
    }

    [Fact]
    public async Task A_stale_snapshot_and_a_snapshot_of_another_subject_record_nothing()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(AppStore(2));

        Assert.Equal(StoreGrantWriteResult.Stale, await store.ApplyStoreGrantAsync(AppStore(1) with { SubscriptionStatus = SubscriptionStatus.Refunded }));
        Assert.Equal(StoreGrantWriteResult.BoundToOtherSubject, await store.ApplyStoreGrantAsync(AppStore(3) with { Subject = TestData.Bob, SubscriptionStatus = SubscriptionStatus.Refunded }));

        Assert.Single(await Events(store, Key));
        Assert.Null((await Chain(store, Key)).EndedAt);
    }

    [Fact]
    public async Task A_new_period_is_a_renewal_at_the_start_of_the_period()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(AppStore());

        await store.ApplyStoreGrantAsync(AppStore(1) with { ExpiresAt = End.AddDays(30) });

        var renewed = (await Events(store, Key))[1];
        Assert.Equal(SubscriptionEventType.Renewed, renewed.Type);
        Assert.Equal(End, renewed.OccurredAt);
        Assert.Equal(End.AddDays(30), renewed.ExpiresAt);
    }

    [Fact]
    public async Task Auto_renew_off_then_the_end_is_a_cancellation()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(AppStore());

        await store.ApplyStoreGrantAsync(AppStore(1) with { AutoRenews = false });
        Assert.Equal(TestData.T0.AddMinutes(1), (await Chain(store, Key)).AutoRenewOffAt);
        await store.ApplyStoreGrantAsync(AppStore(2) with { AutoRenews = false, SubscriptionStatus = SubscriptionStatus.Expired });

        var events = await Events(store, Key);
        Assert.Equal([SubscriptionEventType.Started, SubscriptionEventType.AutoRenewDisabled, SubscriptionEventType.Expired], events.Select(e => e.Type));
        Assert.Equal(TestData.T0.AddMinutes(1), events[1].OccurredAt);
        Assert.Equal(End, events[2].OccurredAt);
        Assert.Equal(SubscriptionEndReason.Cancelled, events[2].EndReason);
        var chain = await Chain(store, Key);
        Assert.Equal(End, chain.EndedAt);
        Assert.Equal(SubscriptionEndReason.Cancelled, chain.EndReason);
    }

    [Fact]
    public async Task Auto_renew_on_again_clears_the_off_time()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(AppStore());
        await store.ApplyStoreGrantAsync(AppStore(1) with { AutoRenews = false });

        await store.ApplyStoreGrantAsync(AppStore(2));

        Assert.Equal(SubscriptionEventType.AutoRenewEnabled, (await Events(store, Key))[2].Type);
        Assert.Null((await Chain(store, Key)).AutoRenewOffAt);
    }

    [Fact]
    public async Task A_failed_renewal_goes_through_grace_and_hold_to_a_billing_failure()
    {
        var store = await CreateStoreAsync();
        var graceEnd = End.AddDays(6);
        await store.ApplyStoreGrantAsync(AppStore());

        await store.ApplyStoreGrantAsync(AppStore(1) with { SubscriptionStatus = SubscriptionStatus.GracePeriod, GracePeriodEndsAt = graceEnd });
        await store.ApplyStoreGrantAsync(AppStore(2) with { SubscriptionStatus = SubscriptionStatus.OnHold, GracePeriodEndsAt = null });
        Assert.Null((await Chain(store, Key)).EndedAt);
        await store.ApplyStoreGrantAsync(AppStore(3) with { SubscriptionStatus = SubscriptionStatus.Expired });

        var events = await Events(store, Key);
        Assert.Equal(
            [SubscriptionEventType.Started, SubscriptionEventType.GracePeriodEntered, SubscriptionEventType.OnHold, SubscriptionEventType.Expired],
            events.Select(e => e.Type).Order());
        Assert.Equal(End, events.Single(e => e.Type == SubscriptionEventType.GracePeriodEntered).OccurredAt);
        Assert.Equal(graceEnd, events.Single(e => e.Type == SubscriptionEventType.OnHold).OccurredAt);
        Assert.Equal(SubscriptionEndReason.BillingFailure, (await Chain(store, Key)).EndReason);
    }

    [Fact]
    public async Task A_recovery_with_a_new_period_is_also_a_renewal()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(AppStore() with { IsFreeTrial = true });
        await store.ApplyStoreGrantAsync(AppStore(1) with { SubscriptionStatus = SubscriptionStatus.GracePeriod, GracePeriodEndsAt = End.AddDays(6) });

        await store.ApplyStoreGrantAsync(AppStore(2) with { ExpiresAt = End.AddDays(30), IsFreeTrial = false });

        var events = await Events(store, Key);
        Assert.Equal(
            [SubscriptionEventType.Started, SubscriptionEventType.Renewed, SubscriptionEventType.GracePeriodEntered, SubscriptionEventType.Recovered],
            events.Select(e => e.Type).Order());
        Assert.Equal(End, events.Single(e => e.Type == SubscriptionEventType.Renewed).OccurredAt);
        Assert.Equal(TestData.T0.AddMinutes(2), events.Single(e => e.Type == SubscriptionEventType.Recovered).OccurredAt);
        Assert.False(events.Single(e => e.Type == SubscriptionEventType.Renewed).IsFreeTrial);
        Assert.True((await Chain(store, Key)).FirstIsFreeTrial);
    }

    [Fact]
    public async Task A_refund_and_a_revoke_end_the_chain_at_the_observed_time()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(AppStore());
        await store.ApplyStoreGrantAsync(AppStore("1000000000000002"));

        await store.ApplyStoreGrantAsync(AppStore(1) with { SubscriptionStatus = SubscriptionStatus.Refunded });
        await store.ApplyStoreGrantAsync(AppStore("1000000000000002", 1) with { SubscriptionStatus = SubscriptionStatus.Revoked });

        var refunded = await Chain(store, Key);
        Assert.Equal(SubscriptionEndReason.Refunded, refunded.EndReason);
        Assert.Equal(TestData.T0.AddMinutes(1), refunded.EndedAt);
        Assert.Equal(SubscriptionEventType.Refunded, (await Events(store, Key))[1].Type);
        Assert.Equal(SubscriptionEndReason.Revoked, (await Chain(store, "1000000000000002")).EndReason);
    }

    [Fact]
    public async Task An_app_store_resubscribe_reopens_the_same_chain()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(AppStore());
        await store.ApplyStoreGrantAsync(AppStore(1) with { AutoRenews = false });
        await store.ApplyStoreGrantAsync(AppStore(2) with { AutoRenews = false, SubscriptionStatus = SubscriptionStatus.Expired });

        await store.ApplyStoreGrantAsync(AppStore(3) with { ExpiresAt = End.AddDays(60) });

        var events = await Events(store, Key);
        Assert.Equal(TestData.T0.AddMinutes(3), events.Single(e => e.Type == SubscriptionEventType.Resubscribed).OccurredAt);
        Assert.Single(events, e => e.Type == SubscriptionEventType.Started);
        var chain = await Chain(store, Key);
        Assert.Null(chain.EndedAt);
        Assert.Null(chain.EndReason);
        Assert.Null(chain.AutoRenewOffAt);
    }

    [Fact]
    public async Task A_product_change_is_a_plan_change()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(AppStore());

        await store.ApplyStoreGrantAsync(AppStore(1) with { Items = [new LineItem { ProductId = "premium_yearly" }] });

        var changed = (await Events(store, Key))[1];
        Assert.Equal(SubscriptionEventType.PlanChanged, changed.Type);
        Assert.Equal("premium_yearly", changed.ProductId);
    }

    [Fact]
    public async Task An_upgrade_before_the_old_end_is_a_plan_change_only_and_a_plan_change_at_the_renewal_is_both()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(AppStore());
        var yearly = new LineItem { ProductId = "premium_yearly" };

        await store.ApplyStoreGrantAsync(AppStore(1) with { Items = [yearly], ExpiresAt = TestData.T0.AddDays(365) });
        Assert.Equal([SubscriptionEventType.Started, SubscriptionEventType.PlanChanged], (await Events(store, Key)).Select(e => e.Type));

        // An early renewal less than one day before the end, with a plan change, is a renewal too.
        var renewedAt = TestData.T0.AddDays(365);
        await store.ApplyStoreGrantAsync(AppStore((int)(renewedAt - TestData.T0).TotalMinutes - 60) with { ExpiresAt = renewedAt.AddDays(30) });
        var events = await Events(store, Key);
        Assert.Equal(4, events.Count);
        Assert.Contains(events, e => e.Type == SubscriptionEventType.Renewed && e.OccurredAt == renewedAt);
        Assert.Equal(2, events.Count(e => e.Type == SubscriptionEventType.PlanChanged));
    }

    [Fact]
    public async Task A_purchase_records_no_history()
    {
        var store = await CreateStoreAsync();

        Assert.Equal(StoreGrantWriteResult.Inserted, await store.ApplyStoreGrantAsync(TestData.Purchase() with { ChainId = "ignored" }));

        Assert.Null((await store.FindStoreGrantAsync(Store.GooglePlay, "test-token-0001"))!.ChainId);
        Assert.Null(await Queries(store).FindSubscriptionChainAsync(Store.GooglePlay, "test-token-0001", TestData.T0));
        Assert.Null(await Queries(store).FindSubscriptionChainAsync(Store.GooglePlay, "ignored", TestData.T0));
        Assert.Empty(await Events(store, "test-token-0001", Store.GooglePlay));
    }

    [Fact]
    public async Task An_unknown_chain_has_no_row_and_no_events()
    {
        var store = await CreateStoreAsync();

        Assert.Null(await Queries(store).FindSubscriptionChainAsync(Store.AppStore, Key, TestData.T0));
        Assert.Empty(await Events(store, Key));
    }

    [Fact]
    public async Task A_google_upgrade_while_the_old_token_gives_access_stays_in_the_chain()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(Google(OldToken));

        await store.ApplyStoreGrantAsync(Google(NewToken, 1) with { LinkedStoreKey = OldToken, Items = [new LineItem { ProductId = "premium", PlanId = "yearly" }] });
        await store.MarkSupersededAsync(Store.GooglePlay, OldToken, NewToken);

        Assert.Equal(OldToken, (await store.FindStoreGrantAsync(Store.GooglePlay, NewToken))!.ChainId);
        var events = await Events(store, OldToken, Store.GooglePlay);
        Assert.Equal([SubscriptionEventType.Started, SubscriptionEventType.PlanChanged], events.Select(e => e.Type));
        Assert.Equal(NewToken, (await Chain(store, OldToken, Store.GooglePlay)).HeadStoreKey);
        Assert.Null(await Queries(store).FindSubscriptionChainAsync(Store.GooglePlay, NewToken, TestData.T0));

        // The old token is not the head: its end is the replacement, not churn.
        await store.ApplyStoreGrantAsync(Google(OldToken, 2) with { SubscriptionStatus = SubscriptionStatus.Expired, AutoRenews = false });
        Assert.Equal(2, (await Events(store, OldToken, Store.GooglePlay)).Count);
        Assert.Null((await Chain(store, OldToken, Store.GooglePlay)).EndedAt);
    }

    [Fact]
    public async Task A_google_upgrade_from_a_legacy_token_keeps_the_chain_when_the_old_token_changes_later()
    {
        var store = await CreateStoreAsync();
        // The legacy path: the deprecated Upsert writes a grant with no chain (ADR-0012).
#pragma warning disable CS0618
        await store.UpsertStoreGrantAsync(Google(OldToken));
#pragma warning restore CS0618

        await store.ApplyStoreGrantAsync(Google(NewToken, 1) with { LinkedStoreKey = OldToken, Items = [new LineItem { ProductId = "premium", PlanId = "yearly" }] });

        // The old grant joins the chain at once: it is not a second chain without an ID.
        Assert.Equal(OldToken, (await store.FindStoreGrantAsync(Store.GooglePlay, OldToken))!.ChainId);
        Assert.Equal(OldToken, (await store.FindStoreGrantAsync(Store.GooglePlay, NewToken))!.ChainId);
        Assert.True((await Chain(store, OldToken, Store.GooglePlay)).IsLegacy);

        // A later snapshot and the end of the old token do not take the head back or end the chain.
        await store.ApplyStoreGrantAsync(Google(OldToken, 2));
        await store.ApplyStoreGrantAsync(Google(OldToken, 3) with { SubscriptionStatus = SubscriptionStatus.Expired, AutoRenews = false });
        var chain = await Chain(store, OldToken, Store.GooglePlay);
        Assert.Equal(NewToken, chain.HeadStoreKey);
        Assert.Null(chain.EndedAt);
        Assert.Empty(await Events(store, OldToken, Store.GooglePlay));

        await store.ApplyStoreGrantAsync(Google(NewToken, 4) with { LinkedStoreKey = OldToken, Items = [new LineItem { ProductId = "premium", PlanId = "yearly" }], ExpiresAt = End.AddDays(365) });
        var renewed = Assert.Single(await Events(store, OldToken, Store.GooglePlay));
        Assert.Equal(SubscriptionEventType.Renewed, renewed.Type);
        Assert.Equal(End, renewed.OccurredAt);
        Assert.Null(await Queries(store).FindSubscriptionChainAsync(Store.GooglePlay, NewToken, TestData.T0));
    }

    [Fact]
    public async Task A_google_token_after_the_old_end_event_starts_a_new_chain()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(Google(OldToken));
        await store.ApplyStoreGrantAsync(Google(OldToken, 1) with { SubscriptionStatus = SubscriptionStatus.Expired, AutoRenews = false });

        await store.ApplyStoreGrantAsync(Google(NewToken, 2) with { LinkedStoreKey = OldToken });

        Assert.Equal(NewToken, (await store.FindStoreGrantAsync(Store.GooglePlay, NewToken))!.ChainId);
        Assert.Equal(SubscriptionEventType.Started, Assert.Single(await Events(store, NewToken, Store.GooglePlay)).Type);
        var old = await Chain(store, OldToken, Store.GooglePlay);
        Assert.Equal(End, old.EndedAt);
        Assert.Equal(OldToken, old.HeadStoreKey);
        Assert.DoesNotContain(await Events(store, OldToken, Store.GooglePlay), e => e.Type == SubscriptionEventType.Resubscribed);
    }

    [Fact]
    public async Task A_google_link_after_the_old_end_time_without_an_end_event_starts_a_new_chain_and_the_old_one_ends_at_query_time()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(Google(OldToken) with { AutoRenews = false });
        var afterEnd = End.AddDays(2);

        // The old grant is still stored as active, but its end time is before the new snapshot.
        await store.ApplyStoreGrantAsync(Google(NewToken) with { LinkedStoreKey = OldToken, ObservedAt = afterEnd, StartedAt = afterEnd, ExpiresAt = afterEnd.AddDays(30) });
        await store.MarkSupersededAsync(Store.GooglePlay, OldToken, NewToken);

        Assert.Equal(NewToken, (await store.FindStoreGrantAsync(Store.GooglePlay, NewToken))!.ChainId);
        Assert.Equal(SubscriptionEventType.Started, Assert.Single(await Events(store, NewToken, Store.GooglePlay)).Type);

        // The superseded old grant is not refreshed, so no snapshot ends its chain. The read ends it.
        Assert.DoesNotContain(await store.ListStoreGrantsToRefreshAsync(afterEnd.AddDays(60), afterEnd.AddDays(60), 10), g => g.StoreKey == OldToken);
        Assert.Null((await Queries(store).FindSubscriptionChainAsync(Store.GooglePlay, OldToken, End.AddTicks(-10)))!.EndedAt);
        var old = (await Queries(store).FindSubscriptionChainAsync(Store.GooglePlay, OldToken, afterEnd))!;
        Assert.Equal(End, old.EndedAt);
        Assert.Equal(SubscriptionEndReason.Cancelled, old.EndReason);
        Assert.Equal([SubscriptionEventType.Started], (await Events(store, OldToken, Store.GooglePlay)).Select(e => e.Type));
        Assert.Null((await Queries(store).FindSubscriptionChainAsync(Store.GooglePlay, NewToken, afterEnd))!.EndedAt);
    }

    [Fact]
    public async Task A_google_link_to_a_grant_on_hold_starts_a_new_chain()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(Google(OldToken));
        await store.ApplyStoreGrantAsync(Google(OldToken, 1) with { SubscriptionStatus = SubscriptionStatus.OnHold });

        await store.ApplyStoreGrantAsync(Google(NewToken, 2) with { LinkedStoreKey = OldToken });

        Assert.Equal(NewToken, (await store.FindStoreGrantAsync(Store.GooglePlay, NewToken))!.ChainId);
        Assert.Equal(OldToken, (await Chain(store, OldToken, Store.GooglePlay)).HeadStoreKey);
    }

    [Fact]
    public async Task A_google_link_to_a_grant_that_is_not_stored_or_of_another_subject_starts_a_new_chain()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(Google(OldToken) with { Subject = TestData.Bob });

        await store.ApplyStoreGrantAsync(Google(NewToken, 1) with { LinkedStoreKey = OldToken });
        await store.ApplyStoreGrantAsync(Google("test-token-new-0003", 1) with { LinkedStoreKey = "test-token-missing" });

        Assert.Equal(NewToken, (await store.FindStoreGrantAsync(Store.GooglePlay, NewToken))!.ChainId);
        Assert.Equal("test-token-new-0003", (await store.FindStoreGrantAsync(Store.GooglePlay, "test-token-new-0003"))!.ChainId);
        Assert.Null(await Queries(store).FindSubscriptionChainAsync(Store.GooglePlay, "test-token-missing", TestData.T0));
    }

    [Fact]
    public async Task A_redelivered_new_token_keeps_its_chain_after_the_old_end_time()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(Google(OldToken));
        await store.ApplyStoreGrantAsync(Google(NewToken, 1) with { LinkedStoreKey = OldToken });

        await store.ApplyStoreGrantAsync(Google(NewToken) with { LinkedStoreKey = OldToken, ObservedAt = End.AddDays(1), ExpiresAt = End.AddDays(30) });

        Assert.Equal(OldToken, (await store.FindStoreGrantAsync(Store.GooglePlay, NewToken))!.ChainId);
        Assert.Equal(
            [SubscriptionEventType.Started, SubscriptionEventType.Renewed],
            (await Events(store, OldToken, Store.GooglePlay)).Select(e => e.Type));
    }

    [Fact]
    public async Task A_legacy_grant_gets_a_legacy_chain_without_a_start_and_without_flips()
    {
        var store = await CreateStoreAsync();
        // The legacy path: the deprecated Upsert writes a grant with no chain (ADR-0012).
#pragma warning disable CS0618
        await store.UpsertStoreGrantAsync(TestData.Subscription());
#pragma warning restore CS0618

        await store.ApplyStoreGrantAsync(AppStore(1) with { AutoRenews = false, Items = [new LineItem { ProductId = "premium_yearly" }] });

        Assert.Empty(await Events(store, Key));
        var chain = await Chain(store, Key);
        Assert.True(chain.IsLegacy);
        Assert.Equal(Start, chain.StartedAt);
        Assert.Null(chain.FirstOfferType);
        Assert.Equal(Key, (await store.FindStoreGrantAsync(Store.AppStore, Key))!.ChainId);

        await store.ApplyStoreGrantAsync(AppStore(2) with { AutoRenews = false, SubscriptionStatus = SubscriptionStatus.Expired, Items = [new LineItem { ProductId = "premium_yearly" }] });
        var expired = Assert.Single(await Events(store, Key));
        Assert.Equal(SubscriptionEndReason.Cancelled, expired.EndReason);
    }

    [Fact]
    public async Task An_end_of_a_legacy_grant_with_an_unknown_auto_renew_state_has_the_reason_other()
    {
        var store = await CreateStoreAsync();
        // The legacy path: the deprecated Upsert writes a grant with no chain (ADR-0012).
#pragma warning disable CS0618
        await store.UpsertStoreGrantAsync(TestData.Subscription());
#pragma warning restore CS0618

        await store.ApplyStoreGrantAsync(AppStore(1) with { SubscriptionStatus = SubscriptionStatus.Expired });

        Assert.Equal(SubscriptionEndReason.Other, (await Chain(store, Key)).EndReason);
        Assert.True((await Chain(store, Key)).IsLegacy);
    }

    [Fact]
    public async Task An_upsert_without_a_chain_id_keeps_the_stored_one()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(AppStore());

        // The legacy path: the deprecated Upsert writes a grant with no chain (ADR-0012).
#pragma warning disable CS0618
        await store.UpsertStoreGrantAsync(AppStore(1) with { ChainId = null });
#pragma warning restore CS0618
        // The legacy path: the deprecated Upsert writes a grant with no chain (ADR-0012).
#pragma warning disable CS0618
        await store.UpsertStoreGrantAsync(AppStore(2) with { ChainId = "other" });
#pragma warning restore CS0618

        Assert.Equal(Key, (await store.FindStoreGrantAsync(Store.AppStore, Key))!.ChainId);
    }

    [Fact]
    public async Task The_new_grant_fields_are_stored()
    {
        var store = await CreateStoreAsync();
        var grant = AppStore() with { AutoRenews = false, OfferType = OfferType.WinBack, IsFreeTrial = true };

        await store.ApplyStoreGrantAsync(grant);

        var found = (await store.FindStoreGrantAsync(Store.AppStore, Key))!;
        Assert.False(found.AutoRenews);
        Assert.Equal(OfferType.WinBack, found.OfferType);
        Assert.True(found.IsFreeTrial);
        Assert.Equal(Start, found.StartedAt);
    }

    [Fact]
    public async Task Parallel_snapshots_of_one_chain_record_each_change_once()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(AppStore());

        // Every snapshot turns auto-renew off: without the chain lock, two of them could both diff against the active row.
        var snapshots = Enumerable.Range(1, 8).Select(i => AppStore(i) with { AutoRenews = false }).Reverse().ToArray();
        await Task.WhenAll(snapshots.Select(s => Task.Run(() => store.ApplyStoreGrantAsync(s))));

        Assert.Single(await Events(store, Key), e => e.Type == SubscriptionEventType.AutoRenewDisabled);
        Assert.Equal(TestData.T0.AddMinutes(8), (await store.FindStoreGrantAsync(Store.AppStore, Key))!.ObservedAt);
    }

    [Fact]
    public async Task Parallel_first_snapshots_of_a_new_chain_start_it_once()
    {
        var store = await CreateStoreAsync();

        var snapshots = Enumerable.Range(0, 8).Select(i => AppStore(i) with { AutoRenews = i % 2 == 0 }).ToArray();
        await Task.WhenAll(snapshots.Select(s => Task.Run(() => store.ApplyStoreGrantAsync(s))));

        Assert.Single(await Events(store, Key), e => e.Type == SubscriptionEventType.Started);
        Assert.Equal(TestData.T0.AddMinutes(7), (await store.FindStoreGrantAsync(Store.AppStore, Key))!.ObservedAt);
    }

    [Fact]
    public void The_records_do_not_print_a_google_play_chain_id()
    {
        var chain = new SubscriptionChain { Store = Store.GooglePlay, Environment = StoreEnvironment.Production, ChainId = OldToken, HeadStoreKey = NewToken };
        var e = new SubscriptionEvent { Store = Store.GooglePlay, Environment = StoreEnvironment.Production, ChainId = OldToken, Type = SubscriptionEventType.Started, OccurredAt = TestData.T0, ObservedAt = TestData.T0 };
        var grant = Google(NewToken) with { ChainId = OldToken };

        Assert.DoesNotContain(OldToken, chain.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(NewToken, chain.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(OldToken, e.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(OldToken, grant.ToString(), StringComparison.Ordinal);
        Assert.Contains(Key, (e with { Store = Store.AppStore, ChainId = Key }).ToString(), StringComparison.Ordinal);
    }

    private static StoreGrant AppStore(int minutes = 0) => AppStore(Key, minutes);

    private static StoreGrant AppStore(string key, int minutes = 0) => TestData.Subscription(key) with
    {
        AutoRenews = true,
        OfferType = OfferType.None,
        IsFreeTrial = false,
        StartedAt = Start,
        ExpiresAt = End,
        ObservedAt = TestData.T0.AddMinutes(minutes),
    };

    private static StoreGrant Google(string token, int minutes = 0) => AppStore(token, minutes) with
    {
        Store = Store.GooglePlay,
        Items = [new LineItem { ProductId = "premium", PlanId = "monthly" }],
    };

    private static ISubscriptionEventQueries Queries(IEntitlementStore store) => (ISubscriptionEventQueries)store;

    private static Task<IReadOnlyList<SubscriptionEvent>> Events(IEntitlementStore store, string chainId, Store which = Store.AppStore) =>
        Queries(store).ListSubscriptionEventsAsync(which, chainId);

    private static async Task<SubscriptionChain> Chain(IEntitlementStore store, string chainId, Store which = Store.AppStore) =>
        (await Queries(store).FindSubscriptionChainAsync(which, chainId, TestData.T0))!;
}
