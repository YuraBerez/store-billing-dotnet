namespace StoreBilling.Entitlements.Tests.Fakes;

/// <summary>Forwards every call to an <see cref="InMemoryEntitlementStore"/>; tests override single members.</summary>
internal class InMemoryEntitlementStoreDecorator : IEntitlementStore
{
    private readonly InMemoryEntitlementStore inner = new();

    public virtual Task<StoreGrant?> FindStoreGrantAsync(Store store, string storeKey, CancellationToken ct = default) => inner.FindStoreGrantAsync(store, storeKey, ct);

    public virtual Task<StoreGrantWriteResult> UpsertStoreGrantAsync(StoreGrant grant, CancellationToken ct = default) => inner.UpsertStoreGrantAsync(grant, ct);

    public virtual Task MarkSupersededAsync(Store store, string oldStoreKey, string newStoreKey, CancellationToken ct = default) => inner.MarkSupersededAsync(store, oldStoreKey, newStoreKey, ct);

    public virtual Task<ActiveGrants> ListActiveGrantsAsync(EntitlementSubject subject, DateTimeOffset now, CancellationToken ct = default) => inner.ListActiveGrantsAsync(subject, now, ct);

    public virtual Task<IReadOnlyList<StoreGrant>> ListStoreGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default) => inner.ListStoreGrantsAsync(subject, skip, take, ct);

    public virtual Task<IReadOnlyList<StoreGrant>> ListStoreGrantsToRefreshAsync(DateTimeOffset expiresBefore, DateTimeOffset observedBefore, int limit, CancellationToken ct = default) => inner.ListStoreGrantsToRefreshAsync(expiresBefore, observedBefore, limit, ct);

    public virtual Task AddManualGrantAsync(ManualGrant grant, CancellationToken ct = default) => inner.AddManualGrantAsync(grant, ct);

    public virtual Task<bool> RevokeManualGrantAsync(Guid id, DateTimeOffset revokedAt, string revokedBy, string? reason, CancellationToken ct = default) => inner.RevokeManualGrantAsync(id, revokedAt, revokedBy, reason, ct);

    public virtual Task<IReadOnlyList<ManualGrant>> ListManualGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default) => inner.ListManualGrantsAsync(subject, skip, take, ct);

    public virtual Task DeleteSubjectAsync(EntitlementSubject subject, CancellationToken ct = default) => inner.DeleteSubjectAsync(subject, ct);
}
