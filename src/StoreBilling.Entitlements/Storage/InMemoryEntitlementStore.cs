namespace StoreBilling.Entitlements;

/// <summary>
/// An <see cref="IEntitlementStore"/> (and <see cref="IEntitlementAdminQueries"/>) in process memory,
/// for tests, samples and hosts with one instance. The data is lost on restart; do not use it with
/// more than one instance. Thread-safe.
/// </summary>
public sealed class InMemoryEntitlementStore : IEntitlementStore, IEntitlementAdminQueries
{
    private readonly object sync = new();
    private readonly Dictionary<(Store Store, string StoreKey), StoreGrant> storeGrants = [];
    private readonly Dictionary<Guid, ManualGrant> manualGrants = [];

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

            storeGrants[key] = copy with { Subject = stored.Subject, SupersededBy = stored.SupersededBy };
            return Task.FromResult(StoreGrantWriteResult.Updated);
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
}
