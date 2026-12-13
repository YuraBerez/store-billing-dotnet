using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

public abstract partial class EntityFrameworkEntitlementStore
{
    // The type filters, built from the shared lists of StatisticsMath, so the in-memory store and SQL
    // cannot disagree. Each is a constant OR chain: every provider translates it to a literal IN, which
    // can seek on ix_events_type_time (type, occurred_at).
    private static readonly Expression<Func<SubscriptionEventEntity, bool>> IsCounted = TypeIn(StatisticsMath.CountedTypes);
    private static readonly Expression<Func<SubscriptionEventEntity, bool>> IsLoss = TypeIn(StatisticsMath.LossTypes);
    private static readonly Expression<Func<SubscriptionEventEntity, bool>> IsGain = TypeIn(StatisticsMath.GainTypes);
    private static readonly Expression<Func<SubscriptionEventEntity, bool>> IsGainOrLoss = TypeIn([.. StatisticsMath.GainTypes, .. StatisticsMath.LossTypes]);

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
        var losses = Events.Where(IsLoss);
        var grants = StoreGrants;
        var churned = await active
            .Where(c => losses.Any(l => l.ChainRowId == c.Id && l.OccurredAt >= start && l.OccurredAt < stop)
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
            .Where(IsCounted)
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
        var cohortChains = events.Where(s => s.Type == SubscriptionEventType.Started && s.IsFreeTrial
            && s.ExpiresAt != null && s.ExpiresAt <= mature && s.OccurredAt >= start && s.OccurredAt < stop);
        var renewals = (await events
            .Where(r => r.Type == SubscriptionEventType.Renewed && !r.IsFreeTrial && r.OccurredAt >= start
                && cohortChains.Any(s => s.ChainRowId == r.ChainRowId))
            .Select(r => new { r.ChainRowId, r.OccurredAt, r.ObservedAt })
            .ToListAsync(ct).ConfigureAwait(false))
            .Select(r => (r.ChainRowId, r.OccurredAt, r.ObservedAt));
        var holds = (await events
            .Where(h => h.Type == SubscriptionEventType.OnHold && h.OccurredAt >= start
                && cohortChains.Any(s => s.ChainRowId == h.ChainRowId))
            .Select(h => new { h.ChainRowId, h.ObservedAt })
            .ToListAsync(ct).ConfigureAwait(false))
            .Select(h => (h.ChainRowId, h.ObservedAt));
        return (rows, StatisticsMath.Trials(cohort, renewals, holds, conversionWindow));
    }

    // The chains that gave access just before t. Mirrors the in-memory store (and the doc of
    // SubscriptionPeriodStatistics.ActiveAtStart): a chain is active when its last gain event has no
    // later loss event (an equal time counts as a loss) and no query-time end before t; a legacy
    // chain without a gain or a loss event before t counts when its head grant gives access at t or
    // when it has a loss event at or after t.
    private IQueryable<SubscriptionChainEntity> ChainsActiveAt(DateTimeOffset t, StoreEnvironment? only, Store? store)
    {
        var events = Events;
        var gains = events.Where(IsGain);
        var losses = events.Where(IsLoss);
        var gainsOrLosses = events.Where(IsGainOrLoss);
        var grants = StoreGrants;
        return Chains.Where(c => (only == null || c.Environment == only) && (store == null || c.Store == store)
            && (c.EndedAt == null || c.EndedAt >= t)
            && ((gains.Any(g => g.ChainRowId == c.Id
                        && g.OccurredAt < t
                        && !losses.Any(l => l.ChainRowId == c.Id && l.OccurredAt >= g.OccurredAt && l.OccurredAt < t))
                    && !(c.EndedAt == null && grants.Any(h => h.Store == c.Store && h.StoreKey == c.HeadStoreKey
                        && (h.SubscriptionStatus == SubscriptionStatus.Active || h.SubscriptionStatus == SubscriptionStatus.GracePeriod)
                        && (h.GracePeriodEndsAt ?? h.ExpiresAt) < t)))
                || (c.IsLegacy && (c.StartedAt == null || c.StartedAt < t)
                    && !gainsOrLosses.Any(e => e.ChainRowId == c.Id && e.OccurredAt < t)
                    && (losses.Any(l => l.ChainRowId == c.Id && l.OccurredAt >= t)
                        || grants.Any(h => h.Store == c.Store && h.StoreKey == c.HeadStoreKey
                            && ((h.SubscriptionStatus == SubscriptionStatus.Active && (h.ExpiresAt == null || h.ExpiresAt > t))
                                || (h.SubscriptionStatus == SubscriptionStatus.GracePeriod && (h.GracePeriodEndsAt == null || h.GracePeriodEndsAt > t))))))));
    }

    private static Expression<Func<SubscriptionEventEntity, bool>> TypeIn(SubscriptionEventType[] types)
    {
        var e = Expression.Parameter(typeof(SubscriptionEventEntity), "e");
        var type = Expression.Property(e, nameof(SubscriptionEventEntity.Type));
        var body = types
            .Select(t => (Expression)Expression.Equal(type, Expression.Constant(t)))
            .Aggregate(Expression.OrElse);
        return Expression.Lambda<Func<SubscriptionEventEntity, bool>>(body, e);
    }
}
