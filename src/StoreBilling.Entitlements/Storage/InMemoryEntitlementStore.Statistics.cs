namespace StoreBilling.Entitlements;

public sealed partial class InMemoryEntitlementStore
{
    /// <inheritdoc />
    public Task<ActiveSubscriptions> GetActiveSubscriptionsAsync(StoreEnvironments environments, DateTimeOffset now, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var set = StatisticsMath.Environments(environments);
        var at = now.ToUniversalTime();
        lock (sync)
        {
            var rows = storeGrants.Values
                .Where(g => g.Kind == GrantKind.Subscription && set.Contains(g.Environment) && g.GrantsAccess(at))
                .Select(g => (g.Store, g.Subject))
                .Distinct()
                .ToList();
            var byStore = rows.GroupBy(r => r.Store).ToDictionary(g => g.Key, g => g.Count());
            return Task.FromResult(new ActiveSubscriptions(byStore, rows.Select(r => r.Subject).Distinct().Count()));
        }
    }

    /// <inheritdoc />
    public Task<SubscriptionPeriodStatistics> GetPeriodStatisticsAsync(PeriodStatisticsQuery query, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var window = StatisticsMath.Check(query);
        if (window.IsEmpty)
        {
            return Task.FromResult(StatisticsMath.ToPeriod(new StatCounts(), 0, 0));
        }

        var set = StatisticsMath.Environments(query.Environments);
        lock (sync)
        {
            var (rows, trials) = Rows(window, set, query.Store, query.TrialConversionWindow);
            var counts = StatisticsMath.Count(rows, trials, [(window.From, window.To)])[0];
            var (active, churned) = ChurnCounts(window, set, query.Store);
            return Task.FromResult(StatisticsMath.ToPeriod(counts, active, churned));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<DailyStatistics>> GetDailyStatisticsAsync(DailyStatisticsQuery query, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (window, days) = StatisticsMath.Check(query);
        var set = StatisticsMath.Environments(query.Environments);
        lock (sync)
        {
            var (rows, trials) = window.IsEmpty ? ([], []) : Rows(window, set, query.Store, query.TrialConversionWindow);
            return Task.FromResult(StatisticsMath.ToDaily(days, StatisticsMath.Count(rows, trials, [.. days.Select(d => (d.StartsAt, d.EndsAt))])));
        }
    }

    private static bool InScope(Store store, StoreEnvironment environment, StoreEnvironment[] set, Store? only) =>
        set.Contains(environment) && (only is null || only == store);

    // The events, the query-time ends and the mature trials of the window. The caller holds the lock.
    private (List<StatEvent> Events, List<StatTrial> Trials) Rows(StatWindow w, StoreEnvironment[] set, Store? only, TimeSpan conversionWindow)
    {
        var scoped = events.Values.Where(e => InScope(e.Store, e.Environment, set, only)).ToList();
        var rows = scoped
            .Where(e => StatisticsMath.CountedTypes.Contains(e.Type) && e.OccurredAt >= w.From && e.OccurredAt < w.To)
            .Select(e => new StatEvent(e.Type, e.IsFreeTrial, e.OccurredAt))
            .ToList();
        foreach (var chain in chains.Values.Where(c => InScope(c.Store, c.Environment, set, only)))
        {
            if (QueryTimeEnd(chain) is { } end && end >= w.From && end < w.To)
            {
                rows.Add(new StatEvent(SubscriptionEventType.Expired, false, end));
            }
        }

        var mature = w.Now - conversionWindow;
        var cohort = scoped
            .Where(e => e.Type == SubscriptionEventType.Started && e.IsFreeTrial && e.ExpiresAt is { } end && end <= mature && e.OccurredAt >= w.From && e.OccurredAt < w.To)
            .Select(e => ((e.Store, e.ChainId), e.OccurredAt, e.ExpiresAt!.Value));
        var renewals = scoped
            .Where(e => e.Type == SubscriptionEventType.Renewed && !e.IsFreeTrial)
            .Select(e => ((e.Store, e.ChainId), e.OccurredAt, e.ObservedAt));
        var holds = scoped
            .Where(e => e.Type == SubscriptionEventType.OnHold)
            .Select(e => ((e.Store, e.ChainId), e.ObservedAt));
        return (rows, StatisticsMath.Trials(cohort, renewals, holds, conversionWindow));
    }

    // The end that an open chain gets from its head grant (see SubscriptionHistory.AsOf), whatever "now" is.
    private DateTimeOffset? QueryTimeEnd(SubscriptionChain chain) =>
        chain.EndedAt is null
        && storeGrants.GetValueOrDefault((chain.Store, chain.HeadStoreKey)) is { SubscriptionStatus: SubscriptionStatus.Active or SubscriptionStatus.GracePeriod } head
            ? head.GracePeriodEndsAt ?? head.ExpiresAt
            : null;

    private (int Active, int Churned) ChurnCounts(StatWindow w, StoreEnvironment[] set, Store? only)
    {
        var active = 0;
        var churned = 0;
        foreach (var chain in chains.Values.Where(c => InScope(c.Store, c.Environment, set, only)))
        {
            var own = events.Values.Where(e => e.Store == chain.Store && string.Equals(e.ChainId, chain.ChainId, StringComparison.Ordinal)).ToList();
            var gains = own.Where(e => StatisticsMath.GainTypes.Contains(e.Type) && e.OccurredAt < w.From).Select(e => e.OccurredAt).ToList();
            var losses = own.Where(e => StatisticsMath.LossTypes.Contains(e.Type) && e.OccurredAt < w.From).Select(e => e.OccurredAt).ToList();
            var end = QueryTimeEnd(chain);

            // A legacy chain with no gain and no loss event before From gave access at From when its
            // head grant gives access then, or when it has a loss event at or after From (the first
            // loss ends an access that it had until then).
            var isActive = !(chain.EndedAt < w.From) && (gains.Count > 0
                ? !losses.Any(l => l >= gains.Max()) && !(end < w.From)
                : chain.IsLegacy && losses.Count == 0 && (chain.StartedAt is null || chain.StartedAt < w.From)
                    && (HeadGivesAccess(chain, w.From) || own.Any(e => StatisticsMath.LossTypes.Contains(e.Type) && e.OccurredAt >= w.From)));
            if (!isActive)
            {
                continue;
            }

            active++;
            var lost = own.Any(e => StatisticsMath.LossTypes.Contains(e.Type) && e.OccurredAt >= w.From && e.OccurredAt < w.To);
            if (lost || (end >= w.From && end < w.To))
            {
                churned++;
            }
        }

        return (active, churned);
    }

    private bool HeadGivesAccess(SubscriptionChain chain, DateTimeOffset at) =>
        storeGrants.GetValueOrDefault((chain.Store, chain.HeadStoreKey)) is { SubscriptionStatus: { } status } head
        && AccessRules.SubscriptionGrantsAccess(status, head.ExpiresAt, head.GracePeriodEndsAt, at);
}
