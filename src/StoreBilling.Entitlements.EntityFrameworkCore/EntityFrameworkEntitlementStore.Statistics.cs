using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

public abstract partial class EntityFrameworkEntitlementStore
{
    private IQueryable<SubscriptionEventEntity> Events => context.Set<SubscriptionEventEntity>().AsNoTracking();

    /// <inheritdoc />
    public async Task<ActiveSubscriptions> GetActiveSubscriptionsAsync(StoreEnvironments environments, DateTimeOffset now, CancellationToken ct = default)
    {
        var only = OnlyEnvironment(StatisticsMath.Environments(environments));
        var rows = await StoreGrants
            .Where(g => g.Kind == GrantKind.Subscription && (only == null || g.Environment == only))
            .Where(GrantsAccess(now.ToUniversalTime()))
            .Select(g => new { g.Store, g.SubjectType, g.SubjectId })
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        return new ActiveSubscriptions(
            rows.GroupBy(r => r.Store).ToDictionary(g => g.Key, g => g.Count()),
            rows.Select(r => (r.SubjectType, r.SubjectId)).Distinct().Count());
    }

    /// <inheritdoc />
    public async Task<SubscriptionPeriodStatistics> GetPeriodStatisticsAsync(PeriodStatisticsQuery query, CancellationToken ct = default)
    {
        var window = StatisticsMath.Check(query);
        if (window.IsEmpty)
        {
            return StatisticsMath.ToPeriod(new StatCounts(), 0, 0);
        }

        var only = OnlyEnvironment(StatisticsMath.Environments(query.Environments));
        var (rows, trials) = await ReadRowsAsync(window, only, query.Store, query.TrialConversionWindow, ct).ConfigureAwait(false);
        var counts = StatisticsMath.Count(rows, trials, [(window.From, window.To)])[0];
        var active = ChainsActiveAt(window.From, only, query.Store);
        var activeAtStart = await active.CountAsync(ct).ConfigureAwait(false);
        var start = window.From;
        var stop = window.To;
        var events = Events;
        var grants = StoreGrants;
        var churned = await active
            .Where(c => events.Any(l => l.ChainRowId == c.Id
                    && (l.Type == SubscriptionEventType.OnHold || l.Type == SubscriptionEventType.Expired || l.Type == SubscriptionEventType.Refunded || l.Type == SubscriptionEventType.Revoked)
                    && l.OccurredAt >= start && l.OccurredAt < stop)
                || (c.EndedAt == null && grants.Any(h => h.Store == c.Store && h.StoreKey == c.HeadStoreKey
                    && (h.SubscriptionStatus == SubscriptionStatus.Active || h.SubscriptionStatus == SubscriptionStatus.GracePeriod)
                    && (h.GracePeriodEndsAt ?? h.ExpiresAt) >= start && (h.GracePeriodEndsAt ?? h.ExpiresAt) < stop)))
            .CountAsync(ct).ConfigureAwait(false);
        return StatisticsMath.ToPeriod(counts, activeAtStart, churned);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DailyStatistics>> GetDailyStatisticsAsync(DailyStatisticsQuery query, CancellationToken ct = default)
    {
        var (window, days) = StatisticsMath.Check(query);
        var only = OnlyEnvironment(StatisticsMath.Environments(query.Environments));
        var (rows, trials) = window.IsEmpty
            ? ([], [])
            : await ReadRowsAsync(window, only, query.Store, query.TrialConversionWindow, ct).ConfigureAwait(false);
        return StatisticsMath.ToDaily(days, StatisticsMath.Count(rows, trials, [.. days.Select(d => (d.StartsAt, d.EndsAt))]));
    }

    // Both environments need no filter (a row has one of the two).
    private static StoreEnvironment? OnlyEnvironment(StoreEnvironment[] set) => set.Length == 1 ? set[0] : null;

    // The events, the query-time ends and the mature trials of the window: projected rows, counted in memory.
    private async Task<(List<StatEvent> Events, List<StatTrial> Trials)> ReadRowsAsync(StatWindow w, StoreEnvironment? only, Store? store, TimeSpan conversionWindow, CancellationToken ct)
    {
        var (start, stop) = (w.From, w.To);
        var mature = w.Now - conversionWindow;
        var events = Events;
        var scoped = events.Where(e => (only == null || e.Environment == only) && (store == null || e.Store == store));

        var rows = (await scoped
            .Where(e => e.OccurredAt >= start && e.OccurredAt < stop)
            .Select(e => new { e.Type, e.IsFreeTrial, e.OccurredAt })
            .ToListAsync(ct).ConfigureAwait(false))
            .Select(e => new StatEvent(e.Type, e.IsFreeTrial, e.OccurredAt))
            .ToList();

        // An open chain whose head grant ends in the window ended then, even when no snapshot said so.
        var ends = await (from c in Chains
                          from h in StoreGrants
                          where c.EndedAt == null && (only == null || c.Environment == only) && (store == null || c.Store == store)
                              && h.Store == c.Store && h.StoreKey == c.HeadStoreKey
                              && (h.SubscriptionStatus == SubscriptionStatus.Active || h.SubscriptionStatus == SubscriptionStatus.GracePeriod)
                              && (h.GracePeriodEndsAt ?? h.ExpiresAt) >= start && (h.GracePeriodEndsAt ?? h.ExpiresAt) < stop
                          select h.GracePeriodEndsAt ?? h.ExpiresAt)
            .ToListAsync(ct).ConfigureAwait(false);
        rows.AddRange(ends.Select(end => new StatEvent(SubscriptionEventType.Expired, false, end!.Value)));

        var cohort = (await scoped
            .Where(e => e.Type == SubscriptionEventType.Started && e.IsFreeTrial && e.ExpiresAt != null && e.ExpiresAt <= mature && e.OccurredAt >= start && e.OccurredAt < stop)
            .Select(e => new { e.ChainRowId, e.OccurredAt, e.ExpiresAt })
            .ToListAsync(ct).ConfigureAwait(false))
            .Select(e => (e.ChainRowId, e.OccurredAt, e.ExpiresAt!.Value));
        var renewals = (await events
            .Where(r => r.Type == SubscriptionEventType.Renewed && !r.IsFreeTrial && r.OccurredAt >= start
                && events.Any(s => s.ChainRowId == r.ChainRowId && s.Type == SubscriptionEventType.Started && s.IsFreeTrial
                    && s.ExpiresAt != null && s.ExpiresAt <= mature && s.OccurredAt >= start && s.OccurredAt < stop))
            .Select(r => new { r.ChainRowId, r.OccurredAt })
            .ToListAsync(ct).ConfigureAwait(false))
            .Select(r => (r.ChainRowId, r.OccurredAt));
        return (rows, StatisticsMath.Trials(cohort, renewals, conversionWindow));
    }

    // The chains that gave access just before t. Mirrors the in-memory store (and the doc of
    // SubscriptionPeriodStatistics.ActiveAtStart): a chain is active when its last gain event has no
    // later loss event (an equal time counts as a loss) and no query-time end before t; a legacy
    // chain without a gain or a loss event counts when its head grant gives access at t.
    private IQueryable<SubscriptionChainEntity> ChainsActiveAt(DateTimeOffset t, StoreEnvironment? only, Store? store)
    {
        var events = Events;
        var grants = StoreGrants;
        return Chains.Where(c => (only == null || c.Environment == only) && (store == null || c.Store == store)
            && (c.EndedAt == null || c.EndedAt >= t)
            && ((events.Any(g => g.ChainRowId == c.Id
                        && (g.Type == SubscriptionEventType.Started || g.Type == SubscriptionEventType.Resubscribed || g.Type == SubscriptionEventType.Recovered)
                        && g.OccurredAt < t
                        && !events.Any(l => l.ChainRowId == c.Id
                            && (l.Type == SubscriptionEventType.OnHold || l.Type == SubscriptionEventType.Expired || l.Type == SubscriptionEventType.Refunded || l.Type == SubscriptionEventType.Revoked)
                            && l.OccurredAt >= g.OccurredAt && l.OccurredAt < t))
                    && !(c.EndedAt == null && grants.Any(h => h.Store == c.Store && h.StoreKey == c.HeadStoreKey
                        && (h.SubscriptionStatus == SubscriptionStatus.Active || h.SubscriptionStatus == SubscriptionStatus.GracePeriod)
                        && (h.GracePeriodEndsAt ?? h.ExpiresAt) < t)))
                || (c.IsLegacy && (c.StartedAt == null || c.StartedAt < t)
                    && !events.Any(e => e.ChainRowId == c.Id && e.OccurredAt < t && e.Type != SubscriptionEventType.Renewed
                        && e.Type != SubscriptionEventType.AutoRenewDisabled && e.Type != SubscriptionEventType.AutoRenewEnabled
                        && e.Type != SubscriptionEventType.PlanChanged && e.Type != SubscriptionEventType.GracePeriodEntered)
                    && grants.Any(h => h.Store == c.Store && h.StoreKey == c.HeadStoreKey
                        && ((h.SubscriptionStatus == SubscriptionStatus.Active && (h.ExpiresAt == null || h.ExpiresAt > t))
                            || (h.SubscriptionStatus == SubscriptionStatus.GracePeriod && (h.GracePeriodEndsAt == null || h.GracePeriodEndsAt > t)))))));
    }
}
