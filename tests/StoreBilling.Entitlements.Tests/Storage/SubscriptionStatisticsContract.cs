using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Storage;

/// <summary>
/// The subscription statistics that every store with <see cref="ISubscriptionStatisticsQueries"/> must
/// answer from the grants and the event history. The in-memory store and each EF Core provider run it.
/// All times are whole days after <see cref="Day0"/>, in UTC.
/// </summary>
public abstract class SubscriptionStatisticsContract
{
    private static readonly DateTimeOffset Day0 = new(2026, 3, 10, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Creates an empty store that also implements <see cref="ISubscriptionStatisticsQueries"/>.</summary>
    protected abstract Task<IEntitlementStore> CreateStoreAsync();

    [Fact]
    public async Task Active_subscriptions_count_distinct_subjects_for_each_store_and_skip_ended_superseded_and_sandbox_grants()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(Grant("a1", "alice", D(0), D(0), D(30)));
        await store.ApplyStoreGrantAsync(Grant("g1", "alice", D(0), D(0), D(30), Store.GooglePlay));
        await store.ApplyStoreGrantAsync(Grant("g2", "bob", D(0), D(0), D(30), Store.GooglePlay));
        await store.ApplyStoreGrantAsync(Grant("a2", "carol", D(-40), D(-40), D(-1)));
        await store.ApplyStoreGrantAsync(Grant("a3", "dave", D(0), D(0), D(-1)) with { SubscriptionStatus = SubscriptionStatus.GracePeriod, GracePeriodEndsAt = D(2) });
        await store.ApplyStoreGrantAsync(Grant("a4", "erin", D(0), D(0), D(30)) with { Environment = StoreEnvironment.Sandbox });
        await store.ApplyStoreGrantAsync(Grant("g3", "frank", D(0), D(0), D(30), Store.GooglePlay));
        await store.ApplyStoreGrantAsync(Grant("g4", "frank", D(0), D(0), D(30), Store.GooglePlay, linked: "g3"));
        await store.MarkSupersededAsync(Store.GooglePlay, "g3", "g4");

        var production = await Q(store).GetActiveSubscriptionsAsync(StoreEnvironments.Production, D(1));
        var all = await Q(store).GetActiveSubscriptionsAsync(StoreEnvironments.Production | StoreEnvironments.Sandbox, D(1));
        var later = await Q(store).GetActiveSubscriptionsAsync(StoreEnvironments.Production, D(3));

        Assert.Equal(2, production.ByStore[Store.AppStore]);
        Assert.Equal(3, production.ByStore[Store.GooglePlay]);
        Assert.Equal(4, production.Subjects);
        Assert.Equal(3, all.ByStore[Store.AppStore]);
        Assert.Equal(5, all.Subjects);
        Assert.Equal(1, later.ByStore[Store.AppStore]);
        await Assert.ThrowsAsync<ArgumentException>(() => Q(store).GetActiveSubscriptionsAsync(StoreEnvironments.None, D(1)));
    }

    [Fact]
    public async Task A_period_counts_starts_returns_flips_losses_churn_and_the_mature_trials()
    {
        var store = await Scenario();

        var s = await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(15), D(15)));

        Assert.Equal(new SubscriptionPeriodStatistics(
            Started: 4,
            StartedTrials: 3,
            Resubscribed: 1,
            AutoRenewDisabled: 1,
            AutoRenewEnabled: 1,
            Expired: 2,
            Lost: 3,
            ActiveAtStart: 2,
            Churned: 2,
            TrialCohort: 2,
            TrialConverted: 1), s);
    }

    [Fact]
    public async Task The_interval_is_half_open_and_serves_the_same_elapsed_time_of_another_day()
    {
        var store = await Scenario();

        // The auto-renew flip happened at exactly D3 00:00.
        Assert.Equal(0, (await Q(store).GetPeriodStatisticsAsync(Period(D(2), D(3), D(15)))).AutoRenewDisabled);
        Assert.Equal(1, (await Q(store).GetPeriodStatisticsAsync(Period(D(3), D(3).AddHours(1), D(15)))).AutoRenewDisabled);
        Assert.Equal(1, (await Q(store).GetPeriodStatisticsAsync(Period(D(1), D(1).AddHours(1), D(15)))).Started);
        Assert.Equal(0, (await Q(store).GetPeriodStatisticsAsync(Period(D(1).AddTicks(10), D(1).AddHours(1), D(15)))).Started);
        // The same hour of the day before: nothing started yet.
        Assert.Equal(0, (await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(0).AddHours(1), D(15)))).Started);
    }

    [Fact]
    public async Task The_daily_series_counts_each_local_day_and_adds_up_to_the_interval()
    {
        var store = await Scenario();
        var period = await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(15), D(15)));

        var days = await Q(store).GetDailyStatisticsAsync(new DailyStatisticsQuery { From = new DateOnly(2026, 3, 10), To = new DateOnly(2026, 3, 24), Now = D(15) });

        Assert.Equal(15, days.Count);
        Assert.Equal(D(3), days[3].StartsAt);
        Assert.Equal(D(4), days[3].EndsAt);
        Assert.Equal(1, days[1].Started);
        Assert.Equal(1, days[3].AutoRenewDisabled);
        Assert.Equal(1, days[4].AutoRenewEnabled);
        Assert.Equal(period.Started, days.Sum(d => d.Started));
        Assert.Equal(period.StartedTrials, days.Sum(d => d.StartedTrials));
        Assert.Equal(period.Resubscribed, days.Sum(d => d.Resubscribed));
        Assert.Equal(period.AutoRenewDisabled, days.Sum(d => d.AutoRenewDisabled));
        Assert.Equal(period.AutoRenewEnabled, days.Sum(d => d.AutoRenewEnabled));
        Assert.Equal(period.Expired, days.Sum(d => d.Expired));
        Assert.Equal(period.Lost, days.Sum(d => d.Lost));
        Assert.Equal(period.TrialCohort, days.Sum(d => d.TrialCohort));
        Assert.Equal(period.TrialConverted, days.Sum(d => d.TrialConverted));
    }

    [Fact]
    public async Task The_daily_series_uses_the_time_zone_for_the_day_boundaries()
    {
        var store = await Scenario();
        var zone = TimeZoneInfo.CreateCustomTimeZone("test-minus-one", TimeSpan.FromHours(-1), "test", "test");

        var days = await Q(store).GetDailyStatisticsAsync(new DailyStatisticsQuery { From = new DateOnly(2026, 3, 9), To = new DateOnly(2026, 3, 12), Now = D(15), TimeZone = zone });

        // B started at D1 00:00 UTC = 23:00 on the day before in UTC-1.
        Assert.Equal(1, days.Single(d => d.Day == new DateOnly(2026, 3, 10)).Started);
        Assert.Equal(0, days.Single(d => d.Day == new DateOnly(2026, 3, 11)).Started);
        Assert.Equal(D(0).AddHours(1), days.Single(d => d.Day == new DateOnly(2026, 3, 10)).StartsAt);
    }

    [Fact]
    public async Task The_environment_and_store_filters_apply_and_the_default_is_production()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(Grant("a1", "alice", D(1), D(1), D(31)));
        await store.ApplyStoreGrantAsync(Grant("a2", "bob", D(1), D(1), D(31)) with { Environment = StoreEnvironment.Sandbox });
        await store.ApplyStoreGrantAsync(Grant("g1", "carol", D(1), D(1), D(31), Store.GooglePlay));

        Assert.Equal(2, (await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(5), D(5)))).Started);
        Assert.Equal(3, (await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(5), D(5)) with { Environments = StoreEnvironments.Production | StoreEnvironments.Sandbox })).Started);
        Assert.Equal(1, (await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(5), D(5)) with { Environments = StoreEnvironments.Sandbox })).Started);
        Assert.Equal(1, (await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(5), D(5)) with { Store = Store.GooglePlay })).Started);
    }

    [Fact]
    public async Task A_google_upgrade_continues_the_chain_and_is_neither_a_start_nor_a_loss()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(Grant("old", "alice", D(-2), D(-2), D(30), Store.GooglePlay));
        await store.ApplyStoreGrantAsync(Grant("new", "alice", D(5), D(5), D(35), Store.GooglePlay, linked: "old"));
        await store.MarkSupersededAsync(Store.GooglePlay, "old", "new");

        var s = await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(10), D(10)));

        Assert.Equal(0, s.Started);
        Assert.Equal(0, s.Lost);
        Assert.Equal(1, s.ActiveAtStart);
        Assert.Equal(0, s.Churned);
    }

    [Fact]
    public async Task A_google_return_after_the_end_is_a_new_start_and_the_old_chain_ends_at_query_time()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(Grant("old", "alice", D(-2), D(-2), D(5), Store.GooglePlay, auto: false));
        await store.ApplyStoreGrantAsync(Grant("new", "alice", D(8), D(8), D(38), Store.GooglePlay, linked: "old"));
        await store.MarkSupersededAsync(Store.GooglePlay, "old", "new");

        var s = await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(10), D(10)));
        var after = await Q(store).GetPeriodStatisticsAsync(Period(D(6), D(10), D(10)));

        Assert.Equal(1, s.Started);
        Assert.Equal(1, s.Expired);
        Assert.Equal(1, s.Lost);
        Assert.Equal(1, s.ActiveAtStart);
        Assert.Equal(1, s.Churned);

        // The old chain is over at D6: it is not in the denominator and not a loss again.
        Assert.Equal(0, after.Expired);
        Assert.Equal(0, after.ActiveAtStart);
        Assert.Equal(0, after.Churned);
    }

    [Fact]
    public async Task A_loss_that_recovers_inside_the_interval_still_counts_as_churn()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(Grant("a1", "alice", D(-5), D(-5), D(5)));
        await store.ApplyStoreGrantAsync(Grant("a1", "alice", D(5).AddHours(1), D(-5), D(5)) with { SubscriptionStatus = SubscriptionStatus.OnHold });
        await store.ApplyStoreGrantAsync(Grant("a1", "alice", D(7), D(-5), D(35)));

        var s = await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(10), D(10)));
        var later = await Q(store).GetPeriodStatisticsAsync(Period(D(8), D(10), D(10)));

        Assert.Equal(1, s.Lost);
        Assert.Equal(1, s.ActiveAtStart);
        Assert.Equal(1, s.Churned);
        Assert.Equal(0, s.Started);
        Assert.Equal(1, later.ActiveAtStart);
        Assert.Equal(0, later.Churned);
    }

    [Fact]
    public async Task A_legacy_chain_is_in_the_denominator_only_when_its_head_grant_gives_access_and_is_never_a_start()
    {
        var store = await CreateStoreAsync();
        // The deprecated Upsert writes a grant with no chain: a legacy fixture (ADR-0012).
#pragma warning disable CS0618
        await store.UpsertStoreGrantAsync(Grant("l1", "alice", D(-5), D(-10), D(30)));
#pragma warning restore CS0618
        await store.ApplyStoreGrantAsync(Grant("l1", "alice", D(-4), D(-10), D(30), auto: false));
        // The deprecated Upsert writes a grant with no chain: a legacy fixture (ADR-0012).
#pragma warning disable CS0618
        await store.UpsertStoreGrantAsync(Grant("l2", "bob", D(-5), D(-10), D(-1)) with { SubscriptionStatus = SubscriptionStatus.Expired });
#pragma warning restore CS0618
        await store.ApplyStoreGrantAsync(Grant("l2", "bob", D(-4), D(-10), D(-1)) with { SubscriptionStatus = SubscriptionStatus.Expired });
        // The deprecated Upsert writes a grant with no chain: a legacy fixture (ADR-0012).
#pragma warning disable CS0618
        await store.UpsertStoreGrantAsync(Grant("l3", "carol", D(-5), D(-10), D(-1)) with { SubscriptionStatus = SubscriptionStatus.Revoked });
#pragma warning restore CS0618
        await store.ApplyStoreGrantAsync(Grant("l3", "carol", D(-4), D(-10), D(-1)) with { SubscriptionStatus = SubscriptionStatus.Revoked });

        var s = await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(10), D(10)));
        var before = await Q(store).GetPeriodStatisticsAsync(Period(D(-20), D(-15), D(10)));

        Assert.Equal(0, s.Started);
        Assert.Equal(1, s.ActiveAtStart);
        Assert.Equal(0, s.Churned);
        Assert.Equal(0, before.ActiveAtStart);
    }

    [Fact]
    public async Task A_legacy_chain_that_loses_access_inside_the_interval_is_active_at_the_start_and_churned()
    {
        var store = await CreateStoreAsync();
        // Stored before the history, then expires at D5: the head grant no longer gives access, but the loss proves access at D0.
        // The deprecated Upsert writes a grant with no chain: a legacy fixture (ADR-0012).
#pragma warning disable CS0618
        await store.UpsertStoreGrantAsync(Grant("l1", "alice", D(-5), D(-10), D(5)));
#pragma warning restore CS0618
        await store.ApplyStoreGrantAsync(Grant("l1", "alice", D(-4), D(-10), D(5), auto: false));
        await store.ApplyStoreGrantAsync(Grant("l1", "alice", D(5).AddHours(1), D(-10), D(5), auto: false) with { SubscriptionStatus = SubscriptionStatus.Expired });
        // Goes on hold at D7 (billing retry).
        // The deprecated Upsert writes a grant with no chain: a legacy fixture (ADR-0012).
#pragma warning disable CS0618
        await store.UpsertStoreGrantAsync(Grant("l2", "bob", D(-5), D(-10), D(7)));
#pragma warning restore CS0618
        await store.ApplyStoreGrantAsync(Grant("l2", "bob", D(7).AddHours(1), D(-10), D(7)) with { SubscriptionStatus = SubscriptionStatus.OnHold });

        var s = await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(10), D(10)));
        var after = await Q(store).GetPeriodStatisticsAsync(Period(D(8), D(10), D(10)));

        Assert.Equal(0, s.Started);
        Assert.Equal(2, s.Lost);
        Assert.Equal(2, s.ActiveAtStart);
        Assert.Equal(2, s.Churned);
        Assert.Equal(0, after.ActiveAtStart);
        Assert.Equal(0, after.Churned);
    }

    [Fact]
    public async Task A_legacy_chain_that_had_ended_before_the_history_is_neither_active_at_the_start_nor_churned()
    {
        var store = await CreateStoreAsync();
        // Stored as active, but its period ended at D-3; the snapshot that says so comes inside the interval.
        // The deprecated Upsert writes a grant with no chain: a legacy fixture (ADR-0012).
#pragma warning disable CS0618
        await store.UpsertStoreGrantAsync(Grant("l1", "alice", D(-5), D(-40), D(-3)));
#pragma warning restore CS0618
        await store.ApplyStoreGrantAsync(Grant("l1", "alice", D(2), D(-40), D(-3)) with { SubscriptionStatus = SubscriptionStatus.Expired });
        // Stored as expired, and expired again.
        // The deprecated Upsert writes a grant with no chain: a legacy fixture (ADR-0012).
#pragma warning disable CS0618
        await store.UpsertStoreGrantAsync(Grant("l2", "bob", D(-5), D(-40), D(-10)) with { SubscriptionStatus = SubscriptionStatus.Expired });
#pragma warning restore CS0618
        await store.ApplyStoreGrantAsync(Grant("l2", "bob", D(2), D(-40), D(-10)) with { SubscriptionStatus = SubscriptionStatus.Expired });

        var s = await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(10), D(10)));

        Assert.Equal(0, s.Lost);
        Assert.Equal(0, s.ActiveAtStart);
        Assert.Equal(0, s.Churned);
    }

    [Fact]
    public async Task A_trial_that_recovers_from_a_billing_retry_converts_only_when_the_recovery_is_inside_the_window()
    {
        var store = await CreateStoreAsync();
        // The trial ends at D8, the charge fails, and the user is back at D10: the paid period starts at D10, inside D8 + 3 days.
        await store.ApplyStoreGrantAsync(Grant("t1", "alice", D(5), D(5), D(8), trial: true));
        await store.ApplyStoreGrantAsync(Grant("t1", "alice", D(8).AddHours(1), D(5), D(8), trial: true) with { SubscriptionStatus = SubscriptionStatus.OnHold });
        await store.ApplyStoreGrantAsync(Grant("t1", "alice", D(10), D(5), D(40)));
        // The trial ends at D9 and the recovery comes at D25, long after D9 + 3 days.
        await store.ApplyStoreGrantAsync(Grant("t2", "bob", D(6), D(6), D(9), trial: true));
        await store.ApplyStoreGrantAsync(Grant("t2", "bob", D(9).AddHours(1), D(6), D(9), trial: true) with { SubscriptionStatus = SubscriptionStatus.OnHold });
        await store.ApplyStoreGrantAsync(Grant("t2", "bob", D(25), D(6), D(55)));

        var s = await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(30), D(30)));
        var wide = await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(30), D(30)) with { TrialConversionWindow = TimeSpan.FromDays(20) });

        Assert.Equal(2, s.TrialCohort);
        Assert.Equal(1, s.TrialConverted);
        Assert.Equal(2, wide.TrialCohort);
        Assert.Equal(2, wide.TrialConverted);
    }

    [Fact]
    public async Task A_trial_conversion_uses_the_period_start_not_the_time_a_host_observed_it()
    {
        var store = await CreateStoreAsync();
        // Converts: the paid period starts at the trial end (D8), the host reads it only at D20.
        await store.ApplyStoreGrantAsync(Grant("t1", "alice", D(5), D(5), D(8), trial: true));
        await store.ApplyStoreGrantAsync(Grant("t1", "alice", D(20), D(5), D(38)));
        // Does not convert: the trial ends, the user returns later and the first renewal is long after the window.
        await store.ApplyStoreGrantAsync(Grant("t2", "bob", D(6), D(6), D(9), trial: true));
        await store.ApplyStoreGrantAsync(Grant("t2", "bob", D(9).AddHours(1), D(6), D(9), trial: true) with { SubscriptionStatus = SubscriptionStatus.Expired });
        await store.ApplyStoreGrantAsync(Grant("t2", "bob", D(20), D(6), D(50)));
        await store.ApplyStoreGrantAsync(Grant("t2", "bob", D(50).AddHours(1), D(6), D(80)));
        // Not mature: the trial end plus the window is after now.
        await store.ApplyStoreGrantAsync(Grant("t3", "carol", D(58), D(58), D(61), trial: true));

        var s = await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(60), D(60)));
        var wide = await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(60), D(60)) with { TrialConversionWindow = TimeSpan.FromDays(50) });

        Assert.Equal(3, s.StartedTrials);
        Assert.Equal(2, s.TrialCohort);
        Assert.Equal(1, s.TrialConverted);
        Assert.Equal(1, s.Resubscribed);
        Assert.Equal(2, wide.TrialCohort);
        Assert.Equal(2, wide.TrialConverted);
    }

    [Fact]
    public async Task An_end_after_now_is_moved_back_to_now_and_an_interval_in_the_future_is_empty()
    {
        var store = await Scenario();

        var exact = await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(15), D(15)));
        var clamped = await Q(store).GetPeriodStatisticsAsync(Period(D(0), D(100), D(15)));
        var future = await Q(store).GetPeriodStatisticsAsync(Period(D(15), D(16), D(15)));

        Assert.Equal(exact, clamped);
        Assert.Equal(new SubscriptionPeriodStatistics(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), future);
    }

    [Fact]
    public async Task An_invalid_query_is_rejected()
    {
        var store = await CreateStoreAsync();
        var q = Q(store);

        await Assert.ThrowsAsync<ArgumentException>(() => q.GetPeriodStatisticsAsync(Period(D(1), D(1), D(5))));
        await Assert.ThrowsAsync<ArgumentException>(() => q.GetPeriodStatisticsAsync(Period(D(2), D(1), D(5))));
        await Assert.ThrowsAsync<ArgumentException>(() => q.GetPeriodStatisticsAsync(Period(D(0), D(401), D(500))));
        await Assert.ThrowsAsync<ArgumentException>(() => q.GetPeriodStatisticsAsync(Period(D(0), D(1), D(5)) with { Environments = StoreEnvironments.None }));
        await Assert.ThrowsAsync<ArgumentException>(() => q.GetPeriodStatisticsAsync(Period(D(0), D(1), D(5)) with { TrialConversionWindow = TimeSpan.FromDays(-1) }));
        await Assert.ThrowsAsync<ArgumentNullException>(() => q.GetPeriodStatisticsAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => q.GetDailyStatisticsAsync(new DailyStatisticsQuery { From = new DateOnly(2026, 3, 5), To = new DateOnly(2026, 3, 4), Now = D(5) }));
        await Assert.ThrowsAsync<ArgumentException>(() => q.GetDailyStatisticsAsync(new DailyStatisticsQuery { From = new DateOnly(2025, 1, 1), To = new DateOnly(2026, 3, 4), Now = D(5) }));
        Assert.Equal(400, (await q.GetDailyStatisticsAsync(new DailyStatisticsQuery { From = new DateOnly(2025, 2, 1), To = new DateOnly(2026, 3, 7), Now = D(5) })).Count);
    }

    // One of each case, all App Store and production. Now is D15.
    private async Task<IEntitlementStore> Scenario()
    {
        var store = await CreateStoreAsync();

        // A: active at the start, expires at D2.
        await store.ApplyStoreGrantAsync(Grant("A", "u-a", D(-28), D(-28), D(2)));
        await store.ApplyStoreGrantAsync(Grant("A", "u-a", D(2).AddHours(1), D(-28), D(2)) with { SubscriptionStatus = SubscriptionStatus.Expired });

        // B: starts at D1, switches auto-renew off at D3 and on at D4.
        await store.ApplyStoreGrantAsync(Grant("B", "u-b", D(1), D(1), D(31)));
        await store.ApplyStoreGrantAsync(Grant("B", "u-b", D(3), D(1), D(31), auto: false));
        await store.ApplyStoreGrantAsync(Grant("B", "u-b", D(4), D(1), D(31)));

        // C: a trial that converts at D8.
        await store.ApplyStoreGrantAsync(Grant("C", "u-c", D(5), D(5), D(8), trial: true));
        await store.ApplyStoreGrantAsync(Grant("C", "u-c", D(8).AddHours(1), D(5), D(38)));

        // D: a trial that expires at D9.
        await store.ApplyStoreGrantAsync(Grant("D", "u-d", D(6), D(6), D(9), trial: true));
        await store.ApplyStoreGrantAsync(Grant("D", "u-d", D(9).AddHours(1), D(6), D(9), trial: true) with { SubscriptionStatus = SubscriptionStatus.Expired });

        // E: a trial that is not mature at D15 (its end plus the 3 days window is D18).
        await store.ApplyStoreGrantAsync(Grant("E", "u-e", D(12), D(12), D(15), trial: true));

        // F: active at the start, refunded at D7.
        await store.ApplyStoreGrantAsync(Grant("F", "u-f", D(-20), D(-20), D(10)));
        await store.ApplyStoreGrantAsync(Grant("F", "u-f", D(7), D(-20), D(10)) with { SubscriptionStatus = SubscriptionStatus.Refunded });

        // G: ended at D-5 (before the start) and returns at D6.
        await store.ApplyStoreGrantAsync(Grant("G", "u-g", D(-30), D(-30), D(-5)));
        await store.ApplyStoreGrantAsync(Grant("G", "u-g", D(-5).AddHours(1), D(-30), D(-5)) with { SubscriptionStatus = SubscriptionStatus.Expired });
        await store.ApplyStoreGrantAsync(Grant("G", "u-g", D(6), D(-30), D(36)));
        return store;
    }

    private static DateTimeOffset D(int days) => Day0.AddDays(days);

    private static PeriodStatisticsQuery Period(DateTimeOffset from, DateTimeOffset to, DateTimeOffset now) =>
        new() { From = from, To = to, Now = now };

    private static ISubscriptionStatisticsQueries Q(IEntitlementStore store) => (ISubscriptionStatisticsQueries)store;

    private static StoreGrant Grant(
        string key,
        string user,
        DateTimeOffset observed,
        DateTimeOffset started,
        DateTimeOffset expires,
        Store which = Store.AppStore,
        bool trial = false,
        bool auto = true,
        string? linked = null) => TestData.Subscription(key) with
        {
            Store = which,
            Subject = EntitlementSubject.User(user),
            Items = [new LineItem { ProductId = "premium_monthly" }],
            AutoRenews = auto,
            OfferType = trial ? OfferType.Introductory : OfferType.None,
            IsFreeTrial = trial,
            StartedAt = started,
            ExpiresAt = expires,
            ObservedAt = observed,
            UpdatedAt = observed,
            LinkedStoreKey = linked,
        };
}
