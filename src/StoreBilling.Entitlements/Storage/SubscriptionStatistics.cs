namespace StoreBilling.Entitlements;

/// <summary>
/// The interval and the filters of <see cref="ISubscriptionStatisticsQueries.GetPeriodStatisticsAsync"/>.
/// Use it for "today so far" against "yesterday at the same elapsed time": the interval of day D is
/// <c>[D 00:00, D 00:00 + (Now - today 00:00))</c>, with the local midnights converted to UTC by the
/// caller. When a local midnight does not exist (a clock change at midnight), the day starts at the
/// first valid local time, as in <see cref="DailyStatistics.StartsAt"/>; a one-day
/// <see cref="ISubscriptionStatisticsQueries.GetDailyStatisticsAsync"/> call gives that start.
/// </summary>
public sealed record PeriodStatisticsQuery
{
    /// <summary>The start of the interval, inclusive.</summary>
    public required DateTimeOffset From { get; init; }

    /// <summary>
    /// The end of the interval, exclusive. An end after <see cref="Now"/> is moved back to
    /// <see cref="Now"/> (nothing has happened after it). The interval is at most 400 days.
    /// </summary>
    public required DateTimeOffset To { get; init; }

    /// <summary>The current time. It has no default, so a test fixes the clock.</summary>
    public required DateTimeOffset Now { get; init; }

    /// <summary>The environments to count. Default: production only. Not <see cref="StoreEnvironments.None"/>.</summary>
    public StoreEnvironments Environments { get; init; } = StoreEnvironments.Production;

    /// <summary>One store, or <see langword="null"/> for all stores.</summary>
    public Store? Store { get; init; }

    /// <summary>
    /// How long after the end of a free trial the first paid period may start and still count as a
    /// conversion. Default: 3 days (a billing retry). Not negative.
    /// </summary>
    public TimeSpan TrialConversionWindow { get; init; } = StatisticsMath.DefaultTrialConversionWindow;
}

/// <summary>The days and the filters of <see cref="ISubscriptionStatisticsQueries.GetDailyStatisticsAsync"/>.</summary>
public sealed record DailyStatisticsQuery
{
    /// <summary>The first local day.</summary>
    public required DateOnly From { get; init; }

    /// <summary>The last local day, inclusive. The range is at most 400 days.</summary>
    public required DateOnly To { get; init; }

    /// <summary>The current time. It has no default, so a test fixes the clock.</summary>
    public required DateTimeOffset Now { get; init; }

    /// <summary>The time zone that defines the day boundaries. Default: UTC.</summary>
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Utc;

    /// <summary>The environments to count. Default: production only. Not <see cref="StoreEnvironments.None"/>.</summary>
    public StoreEnvironments Environments { get; init; } = StoreEnvironments.Production;

    /// <summary>One store, or <see langword="null"/> for all stores.</summary>
    public Store? Store { get; init; }

    /// <summary>See <see cref="PeriodStatisticsQuery.TrialConversionWindow"/>.</summary>
    public TimeSpan TrialConversionWindow { get; init; } = StatisticsMath.DefaultTrialConversionWindow;
}

/// <summary>The subscriptions that give access now, see <see cref="ISubscriptionStatisticsQueries.GetActiveSubscriptionsAsync"/>.</summary>
/// <param name="ByStore">Distinct subjects for each store. A store without an active subscription is not in the map.</param>
/// <param name="Subjects">Distinct subjects over all stores (a subject with two stores counts once).</param>
public sealed record ActiveSubscriptions(IReadOnlyDictionary<Store, int> ByStore, int Subjects);

/// <summary>
/// The counts for one interval. Each count is the number of events with
/// <see cref="SubscriptionEvent.OccurredAt"/> in the interval, so a subscription that is paused for
/// billing and recovers can count in more than one field.
/// </summary>
/// <param name="Started">New subscriptions: chains that started. A Google Play return after the end is a new chain. A legacy chain is never counted.</param>
/// <param name="StartedTrials">The part of <paramref name="Started"/> that began as a free trial.</param>
/// <param name="Resubscribed">Returns on a chain that ended (the App Store return).</param>
/// <param name="AutoRenewDisabled">Auto-renew was switched off: the intent to cancel, not yet a loss of access. A flip off, on, off counts twice.</param>
/// <param name="AutoRenewEnabled">Auto-renew was switched on again.</param>
/// <param name="Expired">Chains that expired (the access ended at the end of the paid period or the grace period).</param>
/// <param name="Lost">All loss events: <see cref="SubscriptionEventType.OnHold"/>, <see cref="SubscriptionEventType.Expired"/>, <see cref="SubscriptionEventType.Refunded"/> and <see cref="SubscriptionEventType.Revoked"/>. A chain that goes on hold and then expires counts twice.</param>
/// <param name="ActiveAtStart">Chains that gave access just before the start of the interval. A legacy chain without a gain or a loss event before that time is counted when its current head grant gives access at that time (an approximation) or when it has a loss event at or after that time.</param>
/// <param name="Churned">Chains from <paramref name="ActiveAtStart"/> that lost access in the interval (gross: a return in the same interval does not cancel it, and also counts in the start fields). The churn rate is <c>Churned / ActiveAtStart</c>; the caller divides.</param>
/// <param name="TrialCohort">Free trials that started in the interval and are mature (the trial end plus the conversion window is not after <see cref="PeriodStatisticsQuery.Now"/>).</param>
/// <param name="TrialConverted">The part of <paramref name="TrialCohort"/> whose first paid period started by the trial end plus the conversion window. A paid period that a recovery from <see cref="SubscriptionStatus.OnHold"/> starts (billing retry, account hold) starts at the recovery.</param>
public sealed record SubscriptionPeriodStatistics(
    int Started,
    int StartedTrials,
    int Resubscribed,
    int AutoRenewDisabled,
    int AutoRenewEnabled,
    int Expired,
    int Lost,
    int ActiveAtStart,
    int Churned,
    int TrialCohort,
    int TrialConverted);

/// <summary>
/// The counts for one local day, see <see cref="ISubscriptionStatisticsQueries.GetDailyStatisticsAsync"/>.
/// The fields are the ones of <see cref="SubscriptionPeriodStatistics"/> for the interval
/// [<paramref name="StartsAt"/>, <paramref name="EndsAt"/>) without churn (churn is for a whole interval).
/// </summary>
/// <param name="Day">The local day.</param>
/// <param name="StartsAt">The start of the day in UTC. A day with a time change is 23 or 25 hours long.</param>
/// <param name="EndsAt">The start of the next day in UTC. The counts of a day that is not over are the counts so far.</param>
/// <param name="Started">See <see cref="SubscriptionPeriodStatistics.Started"/>.</param>
/// <param name="StartedTrials">See <see cref="SubscriptionPeriodStatistics.StartedTrials"/>.</param>
/// <param name="Resubscribed">See <see cref="SubscriptionPeriodStatistics.Resubscribed"/>.</param>
/// <param name="AutoRenewDisabled">See <see cref="SubscriptionPeriodStatistics.AutoRenewDisabled"/>.</param>
/// <param name="AutoRenewEnabled">See <see cref="SubscriptionPeriodStatistics.AutoRenewEnabled"/>.</param>
/// <param name="Expired">See <see cref="SubscriptionPeriodStatistics.Expired"/>.</param>
/// <param name="Lost">See <see cref="SubscriptionPeriodStatistics.Lost"/>.</param>
/// <param name="TrialCohort">See <see cref="SubscriptionPeriodStatistics.TrialCohort"/>.</param>
/// <param name="TrialConverted">See <see cref="SubscriptionPeriodStatistics.TrialConverted"/>.</param>
public sealed record DailyStatistics(
    DateOnly Day,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    int Started,
    int StartedTrials,
    int Resubscribed,
    int AutoRenewDisabled,
    int AutoRenewEnabled,
    int Expired,
    int Lost,
    int TrialCohort,
    int TrialConverted);
