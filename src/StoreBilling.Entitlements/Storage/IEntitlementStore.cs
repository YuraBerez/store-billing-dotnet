namespace StoreBilling.Entitlements;

/// <summary>The result of <see cref="IEntitlementStore.UpsertStoreGrantAsync"/>.</summary>
public enum StoreGrantWriteResult
{
    /// <summary>No grant had the key; the grant was inserted.</summary>
    Inserted,

    /// <summary>The stored grant was older; it was updated.</summary>
    Updated,

    /// <summary>The stored grant has the same or a newer <see cref="StoreGrant.ObservedAt"/>; nothing was written.</summary>
    Stale,

    /// <summary>The stored grant belongs to another subject; nothing was written.</summary>
    BoundToOtherSubject,
}

/// <summary>
/// Storage of store grants and manual grants. The package ships
/// <see cref="InMemoryEntitlementStore"/>; a host can write its own store. Each write must be atomic.
/// A store can also implement <see cref="IEntitlementAdminQueries"/>. A member added in a later
/// version has a default body, so a host store compiles without a change.
/// </summary>
public interface IEntitlementStore
{
    /// <summary>Finds the store grant with the key, or returns <see langword="null"/>.</summary>
    /// <param name="store">The store.</param>
    /// <param name="storeKey">The store key.</param>
    /// <param name="ct">Cancels the read.</param>
    Task<StoreGrant?> FindStoreGrantAsync(Store store, string storeKey, CancellationToken ct = default);

    /// <summary>
    /// An atomic compare-and-set on (<see cref="StoreGrant.Store"/>, <see cref="StoreGrant.StoreKey"/>):
    /// no stored grant: insert (<see cref="StoreGrantWriteResult.Inserted"/>); a stored grant of
    /// another subject: no write (<see cref="StoreGrantWriteResult.BoundToOtherSubject"/>); a stored
    /// grant with the same or a newer <see cref="StoreGrant.ObservedAt"/>: no write
    /// (<see cref="StoreGrantWriteResult.Stale"/>); else every field from <paramref name="grant"/>
    /// except <see cref="StoreGrant.Subject"/> and <see cref="StoreGrant.SupersededBy"/>, which keep
    /// the stored values (<see cref="StoreGrantWriteResult.Updated"/>).
    /// </summary>
    /// <param name="grant">The grant from a snapshot.</param>
    /// <param name="ct">Cancels the write.</param>
    [Obsolete("Use ApplyStoreGrantAsync. Removed in 2.0.")]
    Task<StoreGrantWriteResult> UpsertStoreGrantAsync(StoreGrant grant, CancellationToken ct = default);

    /// <summary>
    /// The write of <see cref="IEntitlementService"/>: the compare-and-set of
    /// <see cref="UpsertStoreGrantAsync"/>, plus the subscription event history in the same atomic
    /// step. A store that records the history sets <see cref="StoreGrant.ChainId"/>, writes the
    /// <see cref="SubscriptionEvent"/> rows and the <see cref="SubscriptionChain"/> row, and implements
    /// <see cref="ISubscriptionEventQueries"/>. A write that is not
    /// <see cref="StoreGrantWriteResult.Inserted"/> or <see cref="StoreGrantWriteResult.Updated"/>
    /// records nothing. The default body calls <see cref="UpsertStoreGrantAsync"/> and records no
    /// history, so a host store does not change.
    /// </summary>
    /// <param name="grant">The grant from a snapshot.</param>
    /// <param name="ct">Cancels the write.</param>
#pragma warning disable CS0618 // The default body forwards to the member that 2.0 removes.
    Task<StoreGrantWriteResult> ApplyStoreGrantAsync(StoreGrant grant, CancellationToken ct = default) => UpsertStoreGrantAsync(grant, ct);
#pragma warning restore CS0618

    /// <summary>
    /// Sets <see cref="StoreGrant.SupersededBy"/> of the old grant if it is <see langword="null"/>.
    /// Idempotent; does nothing when the old grant is not stored. The service calls it only when the
    /// old and the new grant have the same subject.
    /// </summary>
    /// <param name="store">The store.</param>
    /// <param name="oldStoreKey">The key of the replaced grant.</param>
    /// <param name="newStoreKey">The key of the new grant.</param>
    /// <param name="ct">Cancels the write.</param>
    Task MarkSupersededAsync(Store store, string oldStoreKey, string newStoreKey, CancellationToken ct = default);

    /// <summary>
    /// The read path: only the grants of the subject that can give access at <paramref name="now"/>,
    /// filtered in the query. Store grants: <see cref="StoreGrant.GrantsAccess"/> is true. Manual
    /// grants: <see cref="ManualGrant.IsActive"/> is true. The cost must not grow with the history
    /// of the subject.
    /// </summary>
    /// <param name="subject">The subject.</param>
    /// <param name="now">The moment to check.</param>
    /// <param name="ct">Cancels the read.</param>
    Task<ActiveGrants> ListActiveGrantsAsync(EntitlementSubject subject, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>The whole store grant history of the subject, newest <see cref="StoreGrant.ObservedAt"/> first, paged.</summary>
    /// <param name="subject">The subject.</param>
    /// <param name="skip">The number of grants to skip (0 or more).</param>
    /// <param name="take">The page size (1 or more).</param>
    /// <param name="ct">Cancels the read.</param>
    Task<IReadOnlyList<StoreGrant>> ListStoreGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default);

    /// <summary>
    /// For a reconciliation job: grants that are not superseded, with <see cref="StoreGrant.ExpiresAt"/>
    /// before <paramref name="expiresBefore"/> and <see cref="StoreGrant.ObservedAt"/> before
    /// <paramref name="observedBefore"/>, oldest <see cref="StoreGrant.ObservedAt"/> first.
    /// </summary>
    /// <param name="expiresBefore">The upper bound of the expiry (exclusive).</param>
    /// <param name="observedBefore">The upper bound of the last observation (exclusive).</param>
    /// <param name="limit">The most grants to return (1 or more).</param>
    /// <param name="ct">Cancels the read.</param>
    Task<IReadOnlyList<StoreGrant>> ListStoreGrantsToRefreshAsync(DateTimeOffset expiresBefore, DateTimeOffset observedBefore, int limit, CancellationToken ct = default);

    /// <summary>Adds a manual grant. Its <see cref="ManualGrant.Id"/> must be new.</summary>
    /// <param name="grant">The grant.</param>
    /// <param name="ct">Cancels the write.</param>
    Task AddManualGrantAsync(ManualGrant grant, CancellationToken ct = default);

    /// <summary>
    /// Sets <see cref="ManualGrant.RevokedAt"/>, <see cref="ManualGrant.RevokedBy"/> and
    /// <see cref="ManualGrant.RevokeReason"/> if the grant is not revoked.
    /// </summary>
    /// <param name="id">The grant identifier.</param>
    /// <param name="revokedAt">When the grant is revoked.</param>
    /// <param name="revokedBy">Who revokes it.</param>
    /// <param name="reason">Why, if known.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns><see langword="false"/> when the grant is not stored or is already revoked.</returns>
    Task<bool> RevokeManualGrantAsync(Guid id, DateTimeOffset revokedAt, string revokedBy, string? reason, CancellationToken ct = default);

    /// <summary>The whole manual grant history of the subject, newest <see cref="ManualGrant.GrantedAt"/> first, paged.</summary>
    /// <param name="subject">The subject.</param>
    /// <param name="skip">The number of grants to skip (0 or more).</param>
    /// <param name="take">The page size (1 or more).</param>
    /// <param name="ct">Cancels the read.</param>
    Task<IReadOnlyList<ManualGrant>> ListManualGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default);

    /// <summary>
    /// Finds the manual grant with the identifier when it belongs to the subject, or returns
    /// <see langword="null"/> (an unknown identifier or a grant of another subject).
    /// </summary>
    /// <remarks>
    /// The default body reads <see cref="ListManualGrantsAsync"/> in pages of 100 until it finds the
    /// grant or gets a short page, so its cost grows with the manual grant history of the subject. A
    /// store overrides it with one query (the shipped stores do). Deprecated: the default body is
    /// removed in 2.0, and the member becomes abstract. Override it in a host store.
    /// </remarks>
    /// <param name="subject">The subject.</param>
    /// <param name="id">The grant identifier.</param>
    /// <param name="ct">Cancels the read.</param>
    async Task<ManualGrant?> FindManualGrantAsync(EntitlementSubject subject, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        const int pageSize = 100;
        for (var skip = 0; ; skip += pageSize)
        {
            var page = await ListManualGrantsAsync(subject, skip, pageSize, ct).ConfigureAwait(false);
            foreach (var grant in page)
            {
                if (grant.Id == id)
                {
                    return grant;
                }
            }

            if (page.Count < pageSize)
            {
                return null;
            }
        }
    }

    /// <summary>Removes the store grants and the manual grants of the subject, for example when the account is deleted.</summary>
    /// <param name="subject">The subject.</param>
    /// <param name="ct">Cancels the write.</param>
    Task DeleteSubjectAsync(EntitlementSubject subject, CancellationToken ct = default);
}
