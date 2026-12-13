namespace StoreBilling.Entitlements;

/// <summary>
/// Reads of the subscription event history that <see cref="IEntitlementStore.ApplyStoreGrantAsync"/>
/// records. Optional: <see cref="InMemoryEntitlementStore"/> and the EF Core stores implement it. The
/// store selection methods register it (scoped) over the registered <see cref="IEntitlementStore"/>;
/// when that store does not implement it, <c>GetService&lt;ISubscriptionEventQueries&gt;()</c> returns
/// <see langword="null"/>. The history starts when the store first records it; there is no backfill.
/// </summary>
public interface ISubscriptionEventQueries
{
    /// <summary>
    /// The chain as of <paramref name="now"/>, or <see langword="null"/> when it is not stored. An open
    /// chain whose head grant gives access only until a time before <paramref name="now"/> is returned
    /// as ended at that time (<see cref="SubscriptionChain.EndedAt"/>), because no later snapshot of a
    /// superseded grant ends it.
    /// </summary>
    /// <param name="store">The store.</param>
    /// <param name="chainId">The chain ID (<see cref="StoreGrant.ChainId"/>).</param>
    /// <param name="now">The moment to check.</param>
    /// <param name="ct">Cancels the read.</param>
    Task<SubscriptionChain?> FindSubscriptionChainAsync(Store store, string chainId, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>The events of the chain, oldest <see cref="SubscriptionEvent.OccurredAt"/> first.</summary>
    /// <param name="store">The store.</param>
    /// <param name="chainId">The chain ID (<see cref="StoreGrant.ChainId"/>).</param>
    /// <param name="ct">Cancels the read.</param>
    Task<IReadOnlyList<SubscriptionEvent>> ListSubscriptionEventsAsync(Store store, string chainId, CancellationToken ct = default);
}
