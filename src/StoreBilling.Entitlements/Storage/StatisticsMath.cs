namespace StoreBilling.Entitlements;

/// <summary>An event row that the statistics count.</summary>
internal readonly record struct StatEvent(SubscriptionEventType Type, bool IsFreeTrial, DateTimeOffset At);

/// <summary>A mature free trial: when it started and whether it converted.</summary>
internal readonly record struct StatTrial(DateTimeOffset StartedAt, bool Converted);

internal sealed class StatCounts
{
    public int Started { get; set; }

    public int StartedTrials { get; set; }

    public int Resubscribed { get; set; }

    public int AutoRenewDisabled { get; set; }

    public int AutoRenewEnabled { get; set; }

    public int Expired { get; set; }

    public int Lost { get; set; }

    public int TrialCohort { get; set; }

    public int TrialConverted { get; set; }
}

/// <summary>A half-open UTC interval and the checked query values, shared by every store.</summary>
internal readonly record struct StatWindow(DateTimeOffset From, DateTimeOffset To, DateTimeOffset Now)
{
    public bool IsEmpty => From >= To;
}

/// <summary>The rules of the statistics queries that do not depend on the storage, so every store counts the same way.</summary>
internal static class StatisticsMath
{
    public static readonly TimeSpan DefaultTrialConversionWindow = TimeSpan.FromDays(3);

    public const int MaxDays = 400;

    public static readonly SubscriptionEventType[] GainTypes = [SubscriptionEventType.Started, SubscriptionEventType.Resubscribed, SubscriptionEventType.Recovered];

    public static readonly SubscriptionEventType[] LossTypes = [SubscriptionEventType.OnHold, SubscriptionEventType.Expired, SubscriptionEventType.Refunded, SubscriptionEventType.Revoked];

    /// <summary>The event types that <see cref="Count"/> counts. Every store reads only these rows.</summary>
    public static readonly SubscriptionEventType[] CountedTypes =
        [SubscriptionEventType.Started, SubscriptionEventType.Resubscribed, SubscriptionEventType.AutoRenewDisabled, SubscriptionEventType.AutoRenewEnabled, .. LossTypes];

    public static StoreEnvironment[] Environments(StoreEnvironments environments)
    {
        var list = new List<StoreEnvironment>();
        if (environments.HasFlag(StoreEnvironments.Production))
        {
            list.Add(StoreEnvironment.Production);
        }

        if (environments.HasFlag(StoreEnvironments.Sandbox))
        {
            list.Add(StoreEnvironment.Sandbox);
        }

        return list.Count == 0
            ? throw new ArgumentException("Give at least one environment.", nameof(environments))
            : [.. list];
    }

    public static StatWindow Check(PeriodStatisticsQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        Environments(query.Environments);
        CheckWindow(query.TrialConversionWindow);
        var from = query.From.ToUniversalTime();
        var to = query.To.ToUniversalTime();
        if (from >= to)
        {
            throw new ArgumentException("From must be before To.", nameof(query));
        }

        if (to - from > TimeSpan.FromDays(MaxDays))
        {
            throw new ArgumentException($"The interval is at most {MaxDays} days.", nameof(query));
        }

        var now = query.Now.ToUniversalTime();
        return new StatWindow(from, to > now ? now : to, now);
    }

    public static (StatWindow Window, IReadOnlyList<DayBounds> Days) Check(DailyStatisticsQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(query.TimeZone, nameof(query));
        Environments(query.Environments);
        CheckWindow(query.TrialConversionWindow);
        if (query.From > query.To)
        {
            throw new ArgumentException("From must not be after To.", nameof(query));
        }

        if (query.To.DayNumber - query.From.DayNumber >= MaxDays)
        {
            throw new ArgumentException($"The range is at most {MaxDays} days.", nameof(query));
        }

        var days = StatisticsDays.Bounds(query.From, query.To, query.TimeZone);
        var now = query.Now.ToUniversalTime();
        var end = days[^1].EndsAt;
        return (new StatWindow(days[0].StartsAt, end > now ? now : end, now), days);
    }

    /// <summary>Counts the events and the trials in each interval (sorted, not overlapping) in one pass.</summary>
    public static StatCounts[] Count(IEnumerable<StatEvent> events, IEnumerable<StatTrial> trials, IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)> bounds)
    {
        var counts = new StatCounts[bounds.Count];
        for (var i = 0; i < counts.Length; i++)
        {
            counts[i] = new StatCounts();
        }

        var starts = bounds.Select(b => b.Start).ToArray();
        int Find(DateTimeOffset at)
        {
            var i = Array.BinarySearch(starts, at);
            i = i >= 0 ? i : ~i - 1;
            return i >= 0 && at < bounds[i].End ? i : -1;
        }

        foreach (var e in events)
        {
            if (Find(e.At) is var i and >= 0)
            {
                var c = counts[i];
                switch (e.Type)
                {
                    case SubscriptionEventType.Started:
                        c.Started++;
                        c.StartedTrials += e.IsFreeTrial ? 1 : 0;
                        break;
                    case SubscriptionEventType.Resubscribed:
                        c.Resubscribed++;
                        break;
                    case SubscriptionEventType.AutoRenewDisabled:
                        c.AutoRenewDisabled++;
                        break;
                    case SubscriptionEventType.AutoRenewEnabled:
                        c.AutoRenewEnabled++;
                        break;
                    case SubscriptionEventType.Expired:
                        c.Expired++;
                        c.Lost++;
                        break;
                    case SubscriptionEventType.OnHold or SubscriptionEventType.Refunded or SubscriptionEventType.Revoked:
                        c.Lost++;
                        break;
                    default:
                        break;
                }
            }
        }

        foreach (var t in trials)
        {
            if (Find(t.StartedAt) is var i and >= 0)
            {
                counts[i].TrialCohort++;
                counts[i].TrialConverted += t.Converted ? 1 : 0;
            }
        }

        return counts;
    }

    /// <summary>
    /// A trial converted when its first paid period starts by the trial end plus the window. A paid
    /// <c>Renewed</c> event starts at its <c>OccurredAt</c> (the period start, never the time that a
    /// host observed it). But a renewal that recovers the chain from <c>OnHold</c> (billing retry or
    /// account hold) starts no earlier than the recovery: its <c>OccurredAt</c> is the old end, and the
    /// store starts the paid period at the recovery. So a recovery is the later of the two times, and
    /// the recovery time is the <c>ObservedAt</c> of its snapshot (the time of <c>Recovered</c>).
    /// </summary>
    public static List<StatTrial> Trials<TKey>(
        IEnumerable<(TKey Chain, DateTimeOffset StartedAt, DateTimeOffset ExpiresAt)> cohort,
        IEnumerable<(TKey Chain, DateTimeOffset At, DateTimeOffset ObservedAt)> renewals,
        IEnumerable<(TKey Chain, DateTimeOffset ObservedAt)> holds,
        TimeSpan window)
        where TKey : notnull
    {
        var held = holds.ToLookup(h => h.Chain, h => h.ObservedAt);
        var starts = renewals.ToLookup(
            r => r.Chain,
            r => held[r.Chain].Any(h => h < r.ObservedAt) && r.ObservedAt > r.At ? r.ObservedAt : r.At);
        return [.. cohort.Select(t => new StatTrial(t.StartedAt, starts[t.Chain].Any(at => at <= t.ExpiresAt + window)))];
    }

    public static SubscriptionPeriodStatistics ToPeriod(StatCounts c, int activeAtStart, int churned) => new(
        c.Started, c.StartedTrials, c.Resubscribed, c.AutoRenewDisabled, c.AutoRenewEnabled, c.Expired, c.Lost, activeAtStart, churned, c.TrialCohort, c.TrialConverted);

    public static IReadOnlyList<DailyStatistics> ToDaily(IReadOnlyList<DayBounds> days, StatCounts[] counts) =>
        [.. days.Select((d, i) => new DailyStatistics(
            d.Day, d.StartsAt, d.EndsAt,
            counts[i].Started, counts[i].StartedTrials, counts[i].Resubscribed, counts[i].AutoRenewDisabled, counts[i].AutoRenewEnabled,
            counts[i].Expired, counts[i].Lost, counts[i].TrialCohort, counts[i].TrialConverted))];

    private static void CheckWindow(TimeSpan window)
    {
        if (window < TimeSpan.Zero)
        {
            throw new ArgumentException("The trial conversion window must not be negative.", nameof(window));
        }
    }
}

/// <summary>One local day as a UTC interval.</summary>
internal readonly record struct DayBounds(DateOnly Day, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <summary>Turns local dates and a time zone into UTC day bounds. A day with a time change is 23 or 25 hours.</summary>
internal static class StatisticsDays
{
    public static IReadOnlyList<DayBounds> Bounds(DateOnly from, DateOnly to, TimeZoneInfo zone)
    {
        var days = new List<DayBounds>();
        var start = StartOf(from, zone);
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            var end = StartOf(day.AddDays(1), zone);
            days.Add(new DayBounds(day, start, end));
            start = end;
        }

        return days;
    }

    // A local midnight that does not exist (a clock change at midnight) moves forward to the first valid time.
    private static DateTimeOffset StartOf(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }
}
