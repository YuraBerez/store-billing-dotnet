using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// An <see cref="IEntitlementStore"/> on PostgreSQL through the host's <see cref="DbContext"/>
/// (one store for each context, so register it scoped). The model must contain the tables of
/// <see cref="EntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlements"/>.
/// <para>
/// Each write is one SQL statement that runs at once on the context's connection. The store never
/// calls <see cref="DbContext.SaveChanges()"/>, so it does not save the host's tracked changes. When
/// <c>Database.CurrentTransaction</c> is set, every statement joins it and commits or rolls back with
/// it: start a transaction before the call to commit a grant together with the host's own data.
/// Without one, each statement commits alone. Reads are not tracked, so a read after a write in the
/// same context returns the new state.
/// </para>
/// <para>Times are stored in UTC with microsecond precision and read with offset 0.</para>
/// </summary>
public sealed class EntityFrameworkEntitlementStore : IEntitlementStore
{
    private readonly DbContext context;
    private readonly EntitlementsSql sql;

    /// <summary>Creates the store.</summary>
    /// <param name="context">The host's context with the entitlements model.</param>
    /// <exception cref="StoreConfigurationException">The provider is not PostgreSQL, or the model has no entitlements tables.</exception>
    public EntityFrameworkEntitlementStore(DbContext context)
    {
        sql = EntitlementsSql.For(context);
        this.context = context;
    }

    private IQueryable<StoreGrantEntity> StoreGrants => context.Set<StoreGrantEntity>().AsNoTracking();

    private IQueryable<ManualGrantEntity> ManualGrants => context.Set<ManualGrantEntity>().AsNoTracking();

    /// <inheritdoc />
    public async Task<StoreGrant?> FindStoreGrantAsync(Store store, string storeKey, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(storeKey);
        var entity = await StoreGrants.FirstOrDefaultAsync(g => g.Store == store && g.StoreKey == storeKey, ct).ConfigureAwait(false);
        return entity?.ToGrant();
    }

    /// <inheritdoc />
    /// <remarks>
    /// One <c>INSERT … ON CONFLICT … DO UPDATE … WHERE</c> statement. Parallel first inserts of one key
    /// do not fail on the unique index: the later ones become the conditional update. When nothing is
    /// written, one read tells <see cref="StoreGrantWriteResult.BoundToOtherSubject"/> from
    /// <see cref="StoreGrantWriteResult.Stale"/>.
    /// </remarks>
    public async Task<StoreGrantWriteResult> UpsertStoreGrantAsync(StoreGrant grant, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentNullException.ThrowIfNull(grant.Items);
        ArgumentNullException.ThrowIfNull(grant.Subject);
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
            ObservedAt = grant.ObservedAt.ToUniversalTime(),
            UpdatedAt = grant.UpdatedAt.ToUniversalTime(),
        };

        var written = await context.Database
            .SqlQueryRaw<bool>(sql.UpsertStoreGrant, EntitlementsSql.Parameters(context, sql.UpsertColumns, row))
            .ToListAsync(ct).ConfigureAwait(false);
        if (written.Count > 0)
        {
            return written[0] ? StoreGrantWriteResult.Inserted : StoreGrantWriteResult.Updated;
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
    public async Task MarkSupersededAsync(Store store, string oldStoreKey, string newStoreKey, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(oldStoreKey);
        ArgumentNullException.ThrowIfNull(newStoreKey);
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
        ArgumentNullException.ThrowIfNull(subject);
        var (type, id) = (subject.Type, subject.Id);
        var at = now.ToUniversalTime();

        // The same rule as AccessRules.SubscriptionGrantsAccess; the contract suite pins all of them.
        var storeGrants = await StoreGrants
            .Where(g => g.SubjectType == type && g.SubjectId == id && g.SupersededBy == null
                && ((g.Kind == GrantKind.Subscription
                        && ((g.SubscriptionStatus == SubscriptionStatus.Active && (g.ExpiresAt == null || g.ExpiresAt > at))
                            || (g.SubscriptionStatus == SubscriptionStatus.GracePeriod && (g.GracePeriodEndsAt == null || g.GracePeriodEndsAt > at))))
                    || (g.Kind == GrantKind.Purchase && g.PurchaseState == PurchaseState.Purchased)))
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
        ArgumentNullException.ThrowIfNull(subject);
        CheckPage(skip, take);
        var (type, id) = (subject.Type, subject.Id);
        var page = await StoreGrants
            .Where(g => g.SubjectType == type && g.SubjectId == id)
            .OrderByDescending(g => g.ObservedAt)
            .ThenBy(g => EF.Functions.Collate(g.StoreKey, "C"))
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
            .ThenBy(g => EF.Functions.Collate(g.StoreKey, "C"))
            .Take(limit)
            .ToListAsync(ct).ConfigureAwait(false);
        return due.Select(g => g.ToGrant()).ToArray();
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException">A grant with the same identifier is stored.</exception>
    /// <remarks>An <c>INSERT … ON CONFLICT DO NOTHING</c>: a duplicate does not abort the host's transaction.</remarks>
    public async Task AddManualGrantAsync(ManualGrant grant, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentNullException.ThrowIfNull(grant.Subject);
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
        ArgumentNullException.ThrowIfNull(subject);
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
    /// <remarks>One statement removes the rows of both tables.</remarks>
    public async Task DeleteSubjectAsync(EntitlementSubject subject, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        await context.Database
            .ExecuteSqlRawAsync(sql.DeleteSubject, EntitlementsSql.Parameters(context, sql.DeleteSubjectProperties, subject.Type, subject.Id), ct)
            .ConfigureAwait(false);
    }

    private static void CheckPage(int skip, int take)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
    }
}
