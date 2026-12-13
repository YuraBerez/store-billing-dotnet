namespace StoreBilling.Entitlements;

/// <summary>
/// An <see cref="IEntitlementStore"/> (and <see cref="IEntitlementAdminQueries"/>) in process memory,
/// for tests, samples and hosts with one instance. The data is lost on restart; do not use it with
/// more than one instance. Thread-safe. It records the subscription event history
/// (<see cref="ISubscriptionEventQueries"/>) and answers <see cref="ISubscriptionStatisticsQueries"/>; one lock covers the grant, its events and its chain.
/// </summary>
public sealed partial class InMemoryEntitlementStore : IEntitlementStore, IEntitlementAdminQueries, ISubscriptionEventQueries, ISubscriptionStatisticsQueries
{
    private readonly object sync = new();
    private readonly Dictionary<(Store Store, string StoreKey), StoreGrant> storeGrants = [];
    private readonly Dictionary<Guid, ManualGrant> manualGrants = [];
    private readonly Dictionary<(Store Store, string ChainId), SubscriptionChain> chains = [];
    private readonly Dictionary<(Store Store, string ChainId, SubscriptionEventType Type, DateTimeOffset OccurredAt), SubscriptionEvent> events = [];

    /// <inheritdoc />
    public Task<StoreGrant?> FindStoreGrantAsync(Store store, string storeKey, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(storeKey);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            return Task.FromResult(storeGrants.GetValueOrDefault((store, storeKey)));
        }
    }

    /// <inheritdoc />
    public Task<StoreGrantWriteResult> UpsertStoreGrantAsync(StoreGrant grant, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentNullException.ThrowIfNull(grant.Items);
        ct.ThrowIfCancellationRequested();
        var copy = grant with { Items = [.. grant.Items] };
        lock (sync)
        {
            var key = (grant.Store, grant.StoreKey);
            if (!storeGrants.TryGetValue(key, out var stored))
            {
                storeGrants[key] = copy;
                return Task.FromResult(StoreGrantWriteResult.Inserted);
            }

            if (stored.Subject != grant.Subject)
            {
                return Task.FromResult(StoreGrantWriteResult.BoundToOtherSubject);
            }

            if (stored.ObservedAt >= grant.ObservedAt)
            {
                return Task.FromResult(StoreGrantWriteResult.Stale);
            }

            storeGrants[key] = copy with { Subject = stored.Subject, SupersededBy = stored.SupersededBy, ChainId = stored.ChainId ?? grant.ChainId };
            return Task.FromResult(StoreGrantWriteResult.Updated);
        }
    }

    /// <inheritdoc />
    public Task<StoreGrantWriteResult> ApplyStoreGrantAsync(StoreGrant grant, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentNullException.ThrowIfNull(grant.Items);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            // Every call of the writer completes at once, so the flow runs to its end inside the lock.
            var result = SubscriptionHistory.ApplyAsync(new Writer(this), grant, CancellationToken.None).GetAwaiter().GetResult();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<SubscriptionChain?> FindSubscriptionChainAsync(Store store, string chainId, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(chainId);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            if (!chains.TryGetValue((store, chainId), out var chain))
            {
                return Task.FromResult<SubscriptionChain?>(null);
            }

            return Task.FromResult<SubscriptionChain?>(SubscriptionHistory.AsOf(chain, storeGrants.GetValueOrDefault((store, chain.HeadStoreKey)), now));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<SubscriptionEvent>> ListSubscriptionEventsAsync(Store store, string chainId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(chainId);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            IReadOnlyList<SubscriptionEvent> list = events.Values
                .Where(e => e.Store == store && string.Equals(e.ChainId, chainId, StringComparison.Ordinal))
                .OrderBy(e => e.OccurredAt)
                .ThenBy(e => e.ObservedAt)
                .ThenBy(e => e.Type.ToString(), StringComparer.Ordinal)
                .ToArray();
            return Task.FromResult(list);
        }
    }

    /// <inheritdoc />
    public Task MarkSupersededAsync(Store store, string oldStoreKey, string newStoreKey, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(oldStoreKey);
        ArgumentNullException.ThrowIfNull(newStoreKey);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            if (storeGrants.TryGetValue((store, oldStoreKey), out var stored) && stored.SupersededBy is null)
            {
                storeGrants[(store, oldStoreKey)] = stored with { SupersededBy = newStoreKey };
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<ActiveGrants> ListActiveGrantsAsync(EntitlementSubject subject, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            return Task.FromResult(new ActiveGrants(
                storeGrants.Values.Where(g => g.Subject == subject && g.GrantsAccess(now)).ToArray(),
                manualGrants.Values.Where(g => g.Subject == subject && g.IsActive(now)).ToArray()));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<StoreGrant>> ListStoreGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        CheckPage(skip, take);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            IReadOnlyList<StoreGrant> page = storeGrants.Values
                .Where(g => g.Subject == subject)
                .OrderByDescending(g => g.ObservedAt)
                .ThenBy(g => g.StoreKey, StringComparer.Ordinal)
                .Skip(skip)
                .Take(take)
                .ToArray();
            return Task.FromResult(page);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<StoreGrant>> ListStoreGrantsToRefreshAsync(DateTimeOffset expiresBefore, DateTimeOffset observedBefore, int limit, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            IReadOnlyList<StoreGrant> due = storeGrants.Values
                .Where(g => g.SupersededBy is null && g.ExpiresAt < expiresBefore && g.ObservedAt < observedBefore)
                .OrderBy(g => g.ObservedAt)
                .ThenBy(g => g.StoreKey, StringComparer.Ordinal)
                .Take(limit)
                .ToArray();
            return Task.FromResult(due);
        }
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException">A grant with the same identifier is stored.</exception>
    public Task AddManualGrantAsync(ManualGrant grant, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(grant);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            if (!manualGrants.TryAdd(grant.Id, grant))
            {
                throw new ArgumentException($"A manual grant with the identifier {grant.Id} is already stored.", nameof(grant));
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> RevokeManualGrantAsync(Guid id, DateTimeOffset revokedAt, string revokedBy, string? reason, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(revokedBy);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            if (!manualGrants.TryGetValue(id, out var stored) || stored.RevokedAt is not null)
            {
                return Task.FromResult(false);
            }

            manualGrants[id] = stored with { RevokedAt = revokedAt, RevokedBy = revokedBy, RevokeReason = reason };
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ManualGrant>> ListManualGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        CheckPage(skip, take);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            IReadOnlyList<ManualGrant> page = manualGrants.Values
                .Where(g => g.Subject == subject)
                .OrderByDescending(g => g.GrantedAt)
                .ThenBy(g => g.Id)
                .Skip(skip)
                .Take(take)
                .ToArray();
            return Task.FromResult(page);
        }
    }

    /// <inheritdoc />
    public Task<ManualGrant?> FindManualGrantAsync(EntitlementSubject subject, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            return Task.FromResult(manualGrants.TryGetValue(id, out var grant) && grant.Subject == subject ? grant : null);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ObservedProduct>> ListObservedProductsAsync(int limit, CancellationToken ct = default)
    {
        AdminQueryArguments.CheckLimit(limit);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            IReadOnlyList<ObservedProduct> products = storeGrants.Values
                .SelectMany(g => g.Items.Select(i => (Product: new ProductRef { Store = g.Store, ProductId = i.ProductId, PlanId = i.PlanId, OfferId = i.OfferId }, g.ObservedAt)))
                .GroupBy(p => p.Product)
                .Select(p => new ObservedProduct(p.Key, p.Max(x => x.ObservedAt)))
                .OrderByDescending(p => p.LastObservedAt)
                .ThenBy(p => p.Product.Store.ToString(), StringComparer.Ordinal)
                .ThenBy(p => p.Product.ProductId, StringComparer.Ordinal)
                .ThenBy(p => p.Product.PlanId, StringComparer.Ordinal)
                .ThenBy(p => p.Product.OfferId, StringComparer.Ordinal)
                .Take(limit)
                .ToArray();
            return Task.FromResult(products);
        }
    }

    /// <inheritdoc />
    public Task<int> CountManualGrantSubjectsAsync(string entitlementKey, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entitlementKey);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            return Task.FromResult(manualGrants.Values
                .Where(g => string.Equals(g.EntitlementKey, entitlementKey, StringComparison.Ordinal)
                    && g.RevokedAt is null && (g.EndsAt is null || g.EndsAt > now))
                .Select(g => g.Subject)
                .Distinct()
                .Count());
        }
    }

    /// <inheritdoc />
    public Task<int> CountStoreGrantSubjectsAsync(IReadOnlyCollection<ProductRef> products, DateTimeOffset now, CancellationToken ct = default)
    {
        AdminQueryArguments.CheckProducts(products);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            return Task.FromResult(storeGrants.Values
                .Where(g => g.GrantsAccess(now) && g.Items.Any(i => products.Any(p => p.Store == g.Store && p.Matches(i))))
                .Select(g => g.Subject)
                .Distinct()
                .Count());
        }
    }

    /// <inheritdoc />
    public Task DeleteSubjectAsync(EntitlementSubject subject, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            foreach (var key in storeGrants.Where(p => p.Value.Subject == subject).Select(p => p.Key).ToList())
            {
                storeGrants.Remove(key);
            }

            foreach (var id in manualGrants.Where(p => p.Value.Subject == subject).Select(p => p.Key).ToList())
            {
                manualGrants.Remove(id);
            }
        }

        return Task.CompletedTask;
    }

    private static void CheckPage(int skip, int take)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
    }

    /// <summary>The history writer over the dictionaries; the caller holds the lock.</summary>
    private sealed class Writer(InMemoryEntitlementStore owner) : ISubscriptionHistoryWriter
    {
        public Task<StoreGrant?> FindGrantAsync(Store store, string storeKey, CancellationToken ct) =>
            Task.FromResult(owner.storeGrants.GetValueOrDefault((store, storeKey)));

        public Task<SubscriptionChain?> LockChainAsync(Store store, StoreEnvironment environment, string chainId, CancellationToken ct) =>
            Task.FromResult(owner.chains.GetValueOrDefault((store, chainId)));

        public Task<StoreGrantWriteResult> UpsertGrantAsync(StoreGrant grant, CancellationToken ct) => owner.UpsertStoreGrantAsync(grant, ct);

        public Task SaveChainAsync(SubscriptionChain chain, IReadOnlyList<SubscriptionEvent> events, CancellationToken ct)
        {
            owner.chains[(chain.Store, chain.ChainId)] = chain;
            foreach (var e in events)
            {
                owner.events.TryAdd((e.Store, e.ChainId, e.Type, e.OccurredAt), e);
            }

            return Task.CompletedTask;
        }

        public Task DropNewChainAsync(Store store, string chainId, CancellationToken ct) => Task.CompletedTask;

        public Task SetGrantChainAsync(Store store, string storeKey, string chainId, CancellationToken ct)
        {
            if (owner.storeGrants.TryGetValue((store, storeKey), out var grant) && grant.ChainId is null)
            {
                owner.storeGrants[(store, storeKey)] = grant with { ChainId = chainId };
            }

            return Task.CompletedTask;
        }
    }
}
