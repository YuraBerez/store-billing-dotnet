namespace StoreBilling.Entitlements;

/// <summary>
/// Aggregate counts over the store grants and the subscription event history, for a dashboard.
/// Optional: <see cref="InMemoryEntitlementStore"/> and the EF Core stores implement it. The store
/// selection methods register it (scoped) over the registered <see cref="IEntitlementStore"/>; when
/// that store does not implement it, <c>GetService&lt;ISubscriptionStatisticsQueries&gt;()</c> returns
/// <see langword="null"/>. The counts cover the history that the store recorded (there is no
/// backfill), see <see cref="ISubscriptionEventQueries"/>.
/// <para>
/// Store differences. A Google Play user who returns after the end gets a new purchase token, so a
/// return is a new chain: it counts as <see cref="SubscriptionPeriodStatistics.Started"/>, and the end
/// of the old chain counts as a loss. An App Store user who returns keeps the original transaction,
/// so a return is <see cref="SubscriptionPeriodStatistics.Resubscribed"/>, not a start. A Google
/// upgrade or downgrade (a new token that is linked to the old one while the old one still gives
/// access) continues the chain and is neither a start nor a loss.
/// </para>
/// <para>
/// A chain that the store created from a grant it already stored (a legacy chain) has no start event
/// and may have no events at all. It is never counted as a start. Its state at a past time is
/// approximated with its current head grant (see <see cref="SubscriptionPeriodStatistics.ActiveAtStart"/>).
/// </para>
/// </summary>
public interface ISubscriptionStatisticsQueries
{
    /// <summary>
    /// The subscriptions that give access at <paramref name="now"/>: store grants of subscriptions that
    /// are not superseded and whose end (<see cref="StoreGrant.ExpiresAt"/>, or
    /// <see cref="StoreGrant.GracePeriodEndsAt"/> in a grace period) is after <paramref name="now"/>,
    /// counted as distinct subjects. This is the state now, not at a past time.
    /// </summary>
    /// <param name="environments">The environments to count. Not <see cref="StoreEnvironments.None"/>.</param>
    /// <param name="now">The moment to check.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <exception cref="ArgumentException"><paramref name="environments"/> is <see cref="StoreEnvironments.None"/>.</exception>
    Task<ActiveSubscriptions> GetActiveSubscriptionsAsync(StoreEnvironments environments, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>The counts for one half-open interval, see <see cref="PeriodStatisticsQuery"/>.</summary>
    /// <param name="query">The interval and the filters.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <exception cref="ArgumentException">The query is not valid (see <see cref="PeriodStatisticsQuery"/>).</exception>
    Task<SubscriptionPeriodStatistics> GetPeriodStatisticsAsync(PeriodStatisticsQuery query, CancellationToken ct = default);

    /// <summary>The counts for each local day of a range, see <see cref="DailyStatisticsQuery"/>.</summary>
    /// <param name="query">The days and the filters.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <exception cref="ArgumentException">The query is not valid (see <see cref="DailyStatisticsQuery"/>).</exception>
    Task<IReadOnlyList<DailyStatistics>> GetDailyStatisticsAsync(DailyStatisticsQuery query, CancellationToken ct = default);
}
