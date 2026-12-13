using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// An <see cref="IEntitlementStore"/> through the host's <see cref="DbContext"/> (one store for each
/// context, so register it scoped). Use the store class of the package for your database, for example
/// <c>PostgreSqlEntitlementStore</c>, <c>SqlServerEntitlementStore</c> or <c>SqliteEntitlementStore</c>.
/// The model must contain the tables of the model method of that package.
/// <para>
/// Each write is one SQL statement that runs at once on the context's connection. The store never
/// calls <see cref="DbContext.SaveChanges()"/>, so it does not save the host's tracked changes. When
/// <c>Database.CurrentTransaction</c> is set, every statement joins it and commits or rolls back with
/// it: start a transaction before the call to commit a grant together with the host's own data.
/// Without one, each statement commits alone. Reads are not tracked, so a read after a write in the
/// same context returns the new state.
/// </para>
/// <para>Times are stored in UTC with microsecond precision and read with offset 0.</para>
/// <para>
/// A store key, a subject type or a subject ID that ends with a space is rejected with an
/// <see cref="ArgumentException"/>, because some databases ignore trailing spaces in a comparison.
/// </para>
/// <para>
/// The <see cref="IEntitlementAdminQueries"/> read the store grants table without an index on the
/// line items; they are for an admin tool, not for a request path.
/// </para>
/// <para>
/// <see cref="ApplyStoreGrantAsync"/> writes a subscription grant, its events and its chain row in one
/// transaction, under a lock of the chain row: the host's transaction when there is one, else a
/// transaction of the store. On SQLite, start a host transaction with <c>BEGIN IMMEDIATE</c> (the
/// default of <c>Database.BeginTransaction</c>; not a deferred transaction), so that it holds the
/// write lock from its first read.
/// </para>
/// <para>
/// The <see cref="ISubscriptionStatisticsQueries"/> read the event and chain tables with filters on UTC
/// times, and count the days of a series in memory from the matching rows, so the SQL has no time zone
/// function and the three databases count the same way.
/// </para>
/// </summary>
public abstract partial class EntityFrameworkEntitlementStore : IEntitlementStore, IEntitlementAdminQueries, ISubscriptionEventQueries, ISubscriptionStatisticsQueries
{
    private readonly DbContext context;
    private readonly EntitlementsDialect dialect;
    private readonly EntitlementsSql sql;

    /// <summary>Creates the store for the dialect of a provider package.</summary>
    /// <exception cref="StoreConfigurationException">The provider is not the one of the dialect, or the model has no entitlements tables of that dialect.</exception>
    private protected EntityFrameworkEntitlementStore(DbContext context, EntitlementsDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        sql = dialect.For(context);
        this.dialect = dialect;
        this.context = context;
    }

    private IQueryable<StoreGrantEntity> StoreGrants => context.Set<StoreGrantEntity>().AsNoTracking();

    private IQueryable<ManualGrantEntity> ManualGrants => context.Set<ManualGrantEntity>().AsNoTracking();

    private IQueryable<SubscriptionChainEntity> Chains => context.Set<SubscriptionChainEntity>().AsNoTracking();

    /// <inheritdoc />
    public async Task<StoreGrant?> FindStoreGrantAsync(Store store, string storeKey, CancellationToken ct = default)
    {
        EntitlementsKeys.Check(storeKey);
        var entity = await StoreGrants.FirstOrDefaultAsync(g => g.Store == store && g.StoreKey == storeKey, ct).ConfigureAwait(false);
        return entity?.ToGrant();
    }

    /// <inheritdoc />
    /// <remarks>
    /// One atomic write (PostgreSQL and SQLite: <c>INSERT … ON CONFLICT … DO UPDATE … WHERE</c>; SQL
    /// Server: an insert, and on a duplicate key the conditional update). Parallel first inserts of one
    /// key do not give an error to the caller: the later ones become the conditional update. When nothing is
    /// written, one read tells <see cref="StoreGrantWriteResult.BoundToOtherSubject"/> from
    /// <see cref="StoreGrantWriteResult.Stale"/>.
    /// </remarks>
    public async Task<StoreGrantWriteResult> UpsertStoreGrantAsync(StoreGrant grant, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentNullException.ThrowIfNull(grant.Items);
        EntitlementsKeys.Check(grant.StoreKey, nameof(grant));
        EntitlementsKeys.Check(grant.Subject, nameof(grant));
        dialect.CheckKeyLengths(grant.StoreKey, grant.Subject, nameof(grant));
        var row = new StoreGrantEntity
        {
            Id = Guid.NewGuid(),
            Store = grant.Store,
            Environment = grant.Environment,
            Kind = grant.Kind,
            StoreKey = grant.StoreKey,
            SubjectType = grant.Subject.Type,
            SubjectId = grant.Subject.Id,
            AccountToken = grant.AccountToken,
            Items = EntitlementsJson.WriteItems(grant.Items),
            SubscriptionStatus = grant.SubscriptionStatus,
            PurchaseState = grant.PurchaseState,
            ExpiresAt = grant.ExpiresAt?.ToUniversalTime(),
            GracePeriodEndsAt = grant.GracePeriodEndsAt?.ToUniversalTime(),
            LinkedStoreKey = grant.LinkedStoreKey,
            SupersededBy = grant.SupersededBy,
            ChainId = grant.ChainId,
            AutoRenews = grant.AutoRenews,
            OfferType = grant.OfferType,
            IsFreeTrial = grant.IsFreeTrial,
            StartedAt = grant.StartedAt?.ToUniversalTime(),
            ObservedAt = grant.ObservedAt.ToUniversalTime(),
            UpdatedAt = grant.UpdatedAt.ToUniversalTime(),
        };

        var written = await dialect.UpsertStoreGrantAsync(context, sql, row, ct).ConfigureAwait(false);
        if (written is { } inserted)
        {
            return inserted ? StoreGrantWriteResult.Inserted : StoreGrantWriteResult.Updated;
        }

        var stored = await StoreGrants
            .Where(g => g.Store == grant.Store && g.StoreKey == grant.StoreKey)
            .Select(g => new { g.SubjectType, g.SubjectId })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return stored is not null && (stored.SubjectType != grant.Subject.Type || stored.SubjectId != grant.Subject.Id)
            ? StoreGrantWriteResult.BoundToOtherSubject
            : StoreGrantWriteResult.Stale;
    }

    /// <inheritdoc />
    /// <remarks>
    /// A subscription: one transaction (the host's, else the store's): lock the chain row (insert it
    /// if it is missing, then <c>SELECT … FOR UPDATE</c>, <c>UPDLOCK, HOLDLOCK</c> on SQL Server, the
    /// database write lock on SQLite), read the grant, the compare-and-set write, the events (insert
    /// or skip) and the chain row. A purchase: the same single statement as <see cref="UpsertStoreGrantAsync"/>.
    /// </remarks>
    public Task<StoreGrantWriteResult> ApplyStoreGrantAsync(StoreGrant grant, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(grant);
        if (grant.Kind != GrantKind.Subscription)
        {
            return UpsertStoreGrantAsync(grant with { ChainId = null }, ct);
        }

        EntitlementsKeys.Check(grant.StoreKey, nameof(grant));
        EntitlementsKeys.Check(grant.Subject, nameof(grant));
        dialect.CheckKeyLengths(grant.StoreKey, grant.Subject, nameof(grant));
        return EntitlementsTransactions.RunAtomicAsync(
            context,
            token => SubscriptionHistory.ApplyAsync(new HistoryWriter(this), grant, token),
            ct);
    }

    /// <inheritdoc />
    public async Task<SubscriptionChain?> FindSubscriptionChainAsync(Store store, string chainId, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(chainId);
        var row = await Chains.FirstOrDefaultAsync(c => c.Store == store && c.ChainId == chainId, ct).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var head = await FindStoreGrantAsync(store, row.HeadStoreKey, ct).ConfigureAwait(false);
        return SubscriptionHistory.AsOf(row.ToChain(), head, now);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SubscriptionEvent>> ListSubscriptionEventsAsync(Store store, string chainId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(chainId);
        var rowId = await Chains.Where(c => c.Store == store && c.ChainId == chainId).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (rowId is not { } id)
        {
            return [];
        }

        var rows = await context.Set<SubscriptionEventEntity>().AsNoTracking()
            .Where(e => e.ChainRowId == id)
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.ObservedAt)
            .ToListAsync(ct).ConfigureAwait(false);

        // The type is stored as its name; order equal times by the name, ordinal, as the in-memory store does.
        return rows
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.ObservedAt)
            .ThenBy(e => e.Type.ToString(), StringComparer.Ordinal)
            .Select(e => e.ToEvent())
            .ToArray();
    }

    /// <inheritdoc />
    public async Task MarkSupersededAsync(Store store, string oldStoreKey, string newStoreKey, CancellationToken ct = default)
    {
        EntitlementsKeys.Check(oldStoreKey);
        EntitlementsKeys.Check(newStoreKey);
        await context.Set<StoreGrantEntity>()
            .Where(g => g.Store == store && g.StoreKey == oldStoreKey && g.SupersededBy == null)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.SupersededBy, newStoreKey), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Two filtered queries with the rule of <see cref="StoreGrant.GrantsAccess"/> and
    /// <see cref="ManualGrant.IsActive"/>: rows that cannot give access are not loaded.
    /// </remarks>
    public async Task<ActiveGrants> ListActiveGrantsAsync(EntitlementSubject subject, DateTimeOffset now, CancellationToken ct = default)
    {
        EntitlementsKeys.Check(subject);
        var (type, id) = (subject.Type, subject.Id);
        var at = now.ToUniversalTime();

        var storeGrants = await StoreGrants
            .Where(g => g.SubjectType == type && g.SubjectId == id)
            .Where(GrantsAccess(at))
            .ToListAsync(ct).ConfigureAwait(false);
        var manualGrants = await ManualGrants
            .Where(g => g.SubjectType == type && g.SubjectId == id && g.RevokedAt == null
                && g.StartsAt <= at && (g.EndsAt == null || g.EndsAt > at))
            .ToListAsync(ct).ConfigureAwait(false);

        return new ActiveGrants(
            storeGrants.Select(g => g.ToGrant()).ToArray(),
            manualGrants.Select(g => g.ToGrant()).ToArray());
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<StoreGrant>> ListStoreGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default)
    {
        EntitlementsKeys.Check(subject);
        CheckPage(skip, take);
        var (type, id) = (subject.Type, subject.Id);
        var page = await StoreGrants
            .Where(g => g.SubjectType == type && g.SubjectId == id)
            .OrderByDescending(g => g.ObservedAt)
            .ThenBy(g => EF.Functions.Collate(g.StoreKey, dialect.OrdinalCollation))
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct).ConfigureAwait(false);
        return page.Select(g => g.ToGrant()).ToArray();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<StoreGrant>> ListStoreGrantsToRefreshAsync(DateTimeOffset expiresBefore, DateTimeOffset observedBefore, int limit, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var (expires, observed) = (expiresBefore.ToUniversalTime(), observedBefore.ToUniversalTime());
        var due = await StoreGrants
            .Where(g => g.SupersededBy == null && g.ExpiresAt < expires && g.ObservedAt < observed)
            .OrderBy(g => g.ObservedAt)
            .ThenBy(g => EF.Functions.Collate(g.StoreKey, dialect.OrdinalCollation))
            .Take(limit)
            .ToListAsync(ct).ConfigureAwait(false);
        return due.Select(g => g.ToGrant()).ToArray();
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException">A grant with the same identifier is stored.</exception>
    /// <remarks>An insert that skips a stored identifier: a duplicate does not abort the host's transaction.</remarks>
    public async Task AddManualGrantAsync(ManualGrant grant, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(grant);
        EntitlementsKeys.Check(grant.Subject, nameof(grant));
        dialect.CheckKeyLengths(null, grant.Subject, nameof(grant));
        var row = new ManualGrantEntity
        {
            Id = grant.Id,
            SubjectType = grant.Subject.Type,
            SubjectId = grant.Subject.Id,
            EntitlementKey = grant.EntitlementKey,
            StartsAt = grant.StartsAt.ToUniversalTime(),
            EndsAt = grant.EndsAt?.ToUniversalTime(),
            Reason = grant.Reason,
            GrantedBy = grant.GrantedBy,
            GrantedAt = grant.GrantedAt.ToUniversalTime(),
            RevokedAt = grant.RevokedAt?.ToUniversalTime(),
            RevokedBy = grant.RevokedBy,
            RevokeReason = grant.RevokeReason,
        };

        var inserted = await context.Database
            .ExecuteSqlRawAsync(sql.InsertManualGrant, EntitlementsSql.Parameters(context, sql.ManualColumns, row), ct)
            .ConfigureAwait(false);
        if (inserted == 0)
        {
            throw new ArgumentException($"A manual grant with the identifier {grant.Id} is already stored.", nameof(grant));
        }
    }

    /// <inheritdoc />
    public async Task<bool> RevokeManualGrantAsync(Guid id, DateTimeOffset revokedAt, string revokedBy, string? reason, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(revokedBy);
        DateTimeOffset? at = revokedAt.ToUniversalTime();
        var revoked = await context.Set<ManualGrantEntity>()
            .Where(g => g.Id == id && g.RevokedAt == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(g => g.RevokedAt, at).SetProperty(g => g.RevokedBy, revokedBy).SetProperty(g => g.RevokeReason, reason),
                ct).ConfigureAwait(false);
        return revoked == 1;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ManualGrant>> ListManualGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default)
    {
        EntitlementsKeys.Check(subject);
        CheckPage(skip, take);
        var (type, id) = (subject.Type, subject.Id);
        var page = await ManualGrants
            .Where(g => g.SubjectType == type && g.SubjectId == id)
            .OrderByDescending(g => g.GrantedAt)
            .ThenBy(g => g.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct).ConfigureAwait(false);
        return page.Select(g => g.ToGrant()).ToArray();
    }

    /// <inheritdoc />
    /// <remarks>One query by the primary key and the subject.</remarks>
    public async Task<ManualGrant?> FindManualGrantAsync(EntitlementSubject subject, Guid id, CancellationToken ct = default)
    {
        EntitlementsKeys.Check(subject);
        var (type, subjectId) = (subject.Type, subject.Id);
        var entity = await ManualGrants
            .FirstOrDefaultAsync(g => g.Id == id && g.SubjectType == type && g.SubjectId == subjectId, ct).ConfigureAwait(false);
        return entity?.ToGrant();
    }

    /// <inheritdoc />
    /// <remarks>One <c>GROUP BY</c> query over the line items of all store grants (the JSON functions of the database).</remarks>
    public async Task<IReadOnlyList<ObservedProduct>> ListObservedProductsAsync(int limit, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 1000);
        var rows = await dialect.ReadObservedProductsAsync(context, sql, limit, ct).ConfigureAwait(false);
        return rows.Select(r => new ObservedProduct(
            new ProductRef { Store = Enum.Parse<Store>(r.Store), ProductId = r.ProductId, PlanId = r.PlanId, OfferId = r.OfferId },
            r.LastObservedAt.ToUniversalTime())).ToArray();
    }

    /// <inheritdoc />
    public Task<int> CountManualGrantSubjectsAsync(string entitlementKey, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entitlementKey);
        var at = now.ToUniversalTime();
        return ManualGrants
            .Where(g => g.EntitlementKey == entitlementKey && g.RevokedAt == null && (g.EndsAt == null || g.EndsAt > at))
            .Select(g => new { g.SubjectType, g.SubjectId })
            .Distinct()
            .CountAsync(ct);
    }

    /// <inheritdoc />
    /// <remarks>One query: the access rule of <see cref="ListActiveGrantsAsync"/> and a match on the line items.</remarks>
    public Task<int> CountStoreGrantSubjectsAsync(IReadOnlyCollection<ProductRef> products, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(products);
        if (products.Count == 0)
        {
            throw new ArgumentException("Give at least one product.", nameof(products));
        }

        foreach (var product in products)
        {
            ArgumentNullException.ThrowIfNull(product, nameof(products));
        }

        var (query, parameters) = sql.StoreGrantsWithProducts(products);
        return context.Set<StoreGrantEntity>()
            .FromSqlRaw(query, parameters)
            .AsNoTracking()
            .Where(GrantsAccess(now.ToUniversalTime()))
            .Select(g => new { g.SubjectType, g.SubjectId })
            .Distinct()
            .CountAsync(ct);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The rows of both tables go in one atomic step: one statement, or a transaction of the store when
    /// the host has none. Inside the host's transaction, they commit or roll back with it.
    /// </remarks>
    public Task DeleteSubjectAsync(EntitlementSubject subject, CancellationToken ct = default)
    {
        EntitlementsKeys.Check(subject);
        return dialect.DeleteSubjectAsync(context, sql, subject, ct);
    }

    // The rule of StoreGrant.GrantsAccess (and AccessRules.SubscriptionGrantsAccess) as a query
    // filter; the contract suite pins it against the rule for every row.
    private static Expression<Func<StoreGrantEntity, bool>> GrantsAccess(DateTimeOffset at) =>
        g => g.SupersededBy == null
            && ((g.Kind == GrantKind.Subscription
                    && ((g.SubscriptionStatus == SubscriptionStatus.Active && (g.ExpiresAt == null || g.ExpiresAt > at))
                        || (g.SubscriptionStatus == SubscriptionStatus.GracePeriod && (g.GracePeriodEndsAt == null || g.GracePeriodEndsAt > at))))
                || (g.Kind == GrantKind.Purchase && g.PurchaseState == PurchaseState.Purchased));

    private static void CheckPage(int skip, int take)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
    }

    /// <summary>The history writer on the context; it runs inside the transaction of <see cref="ApplyStoreGrantAsync"/>.</summary>
    private sealed class HistoryWriter(EntityFrameworkEntitlementStore owner) : ISubscriptionHistoryWriter
    {
        private readonly Dictionary<string, Guid> rowIds = new(StringComparer.Ordinal);

        public Task<StoreGrant?> FindGrantAsync(Store store, string storeKey, CancellationToken ct) => owner.FindStoreGrantAsync(store, storeKey, ct);

        public async Task<SubscriptionChain?> LockChainAsync(Store store, StoreEnvironment environment, string chainId, CancellationToken ct)
        {
            var context = owner.context;
            var sql = owner.sql;
            var empty = new SubscriptionChainEntity { Id = Guid.NewGuid(), Store = store, Environment = environment, ChainId = chainId, HeadStoreKey = chainId };
            await context.Database
                .ExecuteSqlRawAsync(sql.InsertChain, EntitlementsSql.Parameters(context, sql.ChainColumns, empty), ct)
                .ConfigureAwait(false);
            var rows = await context.Set<SubscriptionChainEntity>()
                .FromSqlRaw(sql.LockChain, EntitlementsSql.Parameters(context, sql.LockChainProperties, store, chainId))
                .AsNoTracking()
                .ToListAsync(ct).ConfigureAwait(false);
            var row = rows.Single();
            rowIds[chainId] = row.Id;
            return row.Id == empty.Id ? null : row.ToChain();
        }

        public Task<StoreGrantWriteResult> UpsertGrantAsync(StoreGrant grant, CancellationToken ct) => owner.UpsertStoreGrantAsync(grant, ct);

        public async Task SaveChainAsync(SubscriptionChain chain, IReadOnlyList<SubscriptionEvent> events, CancellationToken ct)
        {
            var context = owner.context;
            var id = rowIds[chain.ChainId];
            DateTimeOffset? startedAt = chain.StartedAt?.ToUniversalTime();
            DateTimeOffset? autoRenewOffAt = chain.AutoRenewOffAt?.ToUniversalTime();
            DateTimeOffset? endedAt = chain.EndedAt?.ToUniversalTime();
            DateTimeOffset? lastEventAt = chain.LastEventAt?.ToUniversalTime();
            await context.Set<SubscriptionChainEntity>()
                .Where(c => c.Id == id)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(c => c.Environment, chain.Environment)
                        .SetProperty(c => c.HeadStoreKey, chain.HeadStoreKey)
                        .SetProperty(c => c.StartedAt, startedAt)
                        .SetProperty(c => c.FirstOfferType, chain.FirstOfferType)
                        .SetProperty(c => c.FirstIsFreeTrial, chain.FirstIsFreeTrial)
                        .SetProperty(c => c.AutoRenewOffAt, autoRenewOffAt)
                        .SetProperty(c => c.EndedAt, endedAt)
                        .SetProperty(c => c.EndReason, chain.EndReason)
                        .SetProperty(c => c.LastEventAt, lastEventAt)
                        .SetProperty(c => c.IsLegacy, chain.IsLegacy),
                    ct).ConfigureAwait(false);

            foreach (var e in events)
            {
                var row = new SubscriptionEventEntity
                {
                    Id = Guid.NewGuid(),
                    ChainRowId = id,
                    Store = e.Store,
                    Environment = e.Environment,
                    ChainId = e.ChainId,
                    Type = e.Type,
                    OccurredAt = e.OccurredAt.ToUniversalTime(),
                    ObservedAt = e.ObservedAt.ToUniversalTime(),
                    OfferType = e.OfferType,
                    IsFreeTrial = e.IsFreeTrial,
                    AutoRenews = e.AutoRenews,
                    ExpiresAt = e.ExpiresAt?.ToUniversalTime(),
                    ProductId = e.ProductId,
                    EndReason = e.EndReason,
                };
                await context.Database
                    .ExecuteSqlRawAsync(owner.sql.InsertEvent, EntitlementsSql.Parameters(context, owner.sql.EventColumns, row), ct)
                    .ConfigureAwait(false);
            }
        }

        public async Task DropNewChainAsync(Store store, string chainId, CancellationToken ct)
        {
            if (rowIds.Remove(chainId, out var id))
            {
                await owner.context.Set<SubscriptionChainEntity>().Where(c => c.Id == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            }
        }

        public async Task SetGrantChainAsync(Store store, string storeKey, string chainId, CancellationToken ct) =>
            await owner.StoreGrants
                .Where(g => g.Store == store && g.StoreKey == storeKey && g.ChainId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(g => g.ChainId, chainId), ct).ConfigureAwait(false);
    }
}
