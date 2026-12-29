using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;

/// <summary>
/// An <see cref="IEntitlementStore"/> that uses a new context and a new EF store for each call, as a
/// host does with one scope for each request. The contract suites call one store in parallel, and a
/// <see cref="DbContext"/> is not thread-safe.
/// </summary>
internal sealed class PerCallEntitlementStore<TContext>(TestDatabase<TContext> database, EntitlementsDatabase provider) : IEntitlementStore, IEntitlementAdminQueries, ISubscriptionEventQueries, ISubscriptionStatisticsQueries
    where TContext : DbContext
{
    public Task<StoreGrantWriteResult> ApplyStoreGrantAsync(StoreGrant grant, CancellationToken ct = default) =>
        RunAsync(s => s.ApplyStoreGrantAsync(grant, ct));

    public Task<SubscriptionChain?> FindSubscriptionChainAsync(Store store, string chainId, DateTimeOffset now, CancellationToken ct = default) =>
        RunAsync(s => s.FindSubscriptionChainAsync(store, chainId, now, ct));

    public Task<IReadOnlyList<SubscriptionEvent>> ListSubscriptionEventsAsync(Store store, string chainId, CancellationToken ct = default) =>
        RunAsync(s => s.ListSubscriptionEventsAsync(store, chainId, ct));

    public Task<StoreGrant?> FindStoreGrantAsync(Store store, string storeKey, CancellationToken ct = default) =>
        RunAsync(s => s.FindStoreGrantAsync(store, storeKey, ct));

#pragma warning disable CS0618 // Forwards the deprecated member (ADR-0012).
    public Task<StoreGrantWriteResult> UpsertStoreGrantAsync(StoreGrant grant, CancellationToken ct = default) =>
        RunAsync(s => s.UpsertStoreGrantAsync(grant, ct));
#pragma warning restore CS0618

    public Task MarkSupersededAsync(Store store, string oldStoreKey, string newStoreKey, CancellationToken ct = default) =>
        RunAsync(async s => { await s.MarkSupersededAsync(store, oldStoreKey, newStoreKey, ct); return true; });

    public Task<ActiveGrants> ListActiveGrantsAsync(EntitlementSubject subject, DateTimeOffset now, CancellationToken ct = default) =>
        RunAsync(s => s.ListActiveGrantsAsync(subject, now, ct));

    public Task<IReadOnlyList<StoreGrant>> ListStoreGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default) =>
        RunAsync(s => s.ListStoreGrantsAsync(subject, skip, take, ct));

    public Task<IReadOnlyList<StoreGrant>> ListStoreGrantsToRefreshAsync(DateTimeOffset expiresBefore, DateTimeOffset observedBefore, int limit, CancellationToken ct = default) =>
        RunAsync(s => s.ListStoreGrantsToRefreshAsync(expiresBefore, observedBefore, limit, ct));

    public Task AddManualGrantAsync(ManualGrant grant, CancellationToken ct = default) =>
        RunAsync(async s => { await s.AddManualGrantAsync(grant, ct); return true; });

    public Task<bool> RevokeManualGrantAsync(Guid id, DateTimeOffset revokedAt, string revokedBy, string? reason, CancellationToken ct = default) =>
        RunAsync(s => s.RevokeManualGrantAsync(id, revokedAt, revokedBy, reason, ct));

    public Task<IReadOnlyList<ManualGrant>> ListManualGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default) =>
        RunAsync(s => s.ListManualGrantsAsync(subject, skip, take, ct));

    public Task DeleteSubjectAsync(EntitlementSubject subject, CancellationToken ct = default) =>
        RunAsync(async s => { await s.DeleteSubjectAsync(subject, ct); return true; });

    public Task<ManualGrant?> FindManualGrantAsync(EntitlementSubject subject, Guid id, CancellationToken ct = default) =>
        RunAsync(s => s.FindManualGrantAsync(subject, id, ct));

    public Task<IReadOnlyList<ObservedProduct>> ListObservedProductsAsync(int limit, CancellationToken ct = default) =>
        RunAsync(s => s.ListObservedProductsAsync(limit, ct));

    public Task<int> CountManualGrantSubjectsAsync(string entitlementKey, DateTimeOffset now, CancellationToken ct = default) =>
        RunAsync(s => s.CountManualGrantSubjectsAsync(entitlementKey, now, ct));

    public Task<int> CountStoreGrantSubjectsAsync(IReadOnlyCollection<ProductRef> products, DateTimeOffset now, CancellationToken ct = default) =>
        RunAsync(s => s.CountStoreGrantSubjectsAsync(products, now, ct));

    public Task<ActiveSubscriptions> GetActiveSubscriptionsAsync(StoreEnvironments environments, DateTimeOffset now, CancellationToken ct = default) =>
        RunAsync(s => s.GetActiveSubscriptionsAsync(environments, now, ct));

    public Task<SubscriptionPeriodStatistics> GetPeriodStatisticsAsync(PeriodStatisticsQuery query, CancellationToken ct = default) =>
        RunAsync(s => s.GetPeriodStatisticsAsync(query, ct));

    public Task<IReadOnlyList<DailyStatistics>> GetDailyStatisticsAsync(DailyStatisticsQuery query, CancellationToken ct = default) =>
        RunAsync(s => s.GetDailyStatisticsAsync(query, ct));

    private async Task<T> RunAsync<T>(Func<EntityFrameworkEntitlementStore, Task<T>> call)
    {
        await using var context = database.CreateContext();
        return await call(provider.CreateStore(context));
    }
}

/// <summary>An <see cref="IEntitlementCatalogStore"/> with a new context for each call (see <see cref="PerCallEntitlementStore{TContext}"/>).</summary>
internal sealed class PerCallCatalogStore<TContext>(TestDatabase<TContext> database, EntitlementsDatabase provider, EntitlementCatalog? seed) : IEntitlementCatalogStore
    where TContext : DbContext
{
    public async ValueTask<EntitlementCatalog> GetCatalogAsync(CancellationToken ct = default)
    {
        await using var context = database.CreateContext();
        return await provider.CreateCatalogStore(context, seed).GetCatalogAsync(ct);
    }

    public async Task<bool> SaveCatalogAsync(EntitlementCatalog catalog, string expectedVersion, CancellationToken ct = default)
    {
        await using var context = database.CreateContext();
        return await provider.CreateCatalogStore(context, seed).SaveCatalogAsync(catalog, expectedVersion, ct);
    }
}
