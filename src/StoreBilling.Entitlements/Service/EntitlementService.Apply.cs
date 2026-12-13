namespace StoreBilling.Entitlements;

/// <summary>
/// The snapshot rules of <see cref="IEntitlementService"/>: <c>ApplyAsync</c> and <c>RefreshAsync</c>.
/// Order of the checks:
/// 1. A purchase without a store key is rejected.
/// 2. A snapshot that gives no access, for a stored grant, is always stored under the stored owner;
///    a failed binding check is only reported (<see cref="ApplyResult.BindingIssue"/>).
/// 3. Otherwise the environment, the account token and the owner are checked before the write.
/// 4. The store writes only a newer <see cref="StoreGrant.ObservedAt"/> (compare-and-set), and records
///    the subscription events in the same step (<see cref="IEntitlementStore.ApplyStoreGrantAsync"/>).
/// 5. A linked old purchase is superseded only when the stored new grant gives access and both
///    grants have the same subject; this runs on every later apply until it does.
/// </summary>
internal sealed partial class EntitlementService
{
    /// <summary>The subject of a grant that is not bound yet; it is never stored.</summary>
    private static readonly EntitlementSubject Unbound = new("", "");

    public Task<ApplyResult> ApplyAsync(SubscriptionSnapshot snapshot, EntitlementSubject subject, string? subjectAccountToken, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        CheckSubject(subject);
        return ApplyCoreAsync(FromSnapshot(snapshot), new Binding(subject, subjectAccountToken), ct);
    }

    public Task<ApplyResult> ApplyAsync(PurchaseSnapshot snapshot, EntitlementSubject subject, string? subjectAccountToken, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        CheckSubject(subject);
        return ApplyCoreAsync(FromSnapshot(snapshot), new Binding(subject, subjectAccountToken), ct);
    }

    public Task<ApplyResult> RefreshAsync(SubscriptionSnapshot snapshot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return ApplyCoreAsync(FromSnapshot(snapshot), binding: null, ct);
    }

    public Task<ApplyResult> RefreshAsync(PurchaseSnapshot snapshot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return ApplyCoreAsync(FromSnapshot(snapshot), binding: null, ct);
    }

    private StoreGrant FromSnapshot(SubscriptionSnapshot snapshot) => new()
    {
        Store = snapshot.Store,
        Environment = snapshot.Environment,
        Kind = GrantKind.Subscription,
        StoreKey = snapshot.SubscriptionId,
        Subject = Unbound,
        AccountToken = snapshot.AccountToken,

        // A snapshot from an older store package has no line items: one item for each product.
        Items = snapshot.LineItems.Count > 0
            ? snapshot.LineItems
            : [.. snapshot.ProductIds.Select(id => new LineItem { ProductId = id })],
        SubscriptionStatus = snapshot.Status,
        ExpiresAt = snapshot.ExpiresAt,
        GracePeriodEndsAt = snapshot.GracePeriodEndsAt,
        LinkedStoreKey = snapshot.LinkedPurchaseToken,
        AutoRenews = snapshot.AutoRenews,
        OfferType = snapshot.OfferType,
        IsFreeTrial = snapshot.IsFreeTrial,
        StartedAt = snapshot.StartedAt,
        ObservedAt = ObservedAt(snapshot.Store, snapshot.ObservedAt),
        UpdatedAt = timeProvider.GetUtcNow(),
    };

    private StoreGrant FromSnapshot(PurchaseSnapshot snapshot) => new()
    {
        Store = snapshot.Store,
        Environment = snapshot.Environment,
        Kind = GrantKind.Purchase,
        StoreKey = !string.IsNullOrEmpty(snapshot.PurchaseToken) ? snapshot.PurchaseToken : snapshot.TransactionId ?? "",
        Subject = Unbound,
        AccountToken = snapshot.AccountToken,
        Items = snapshot.LineItems,
        PurchaseState = snapshot.State,
        ObservedAt = ObservedAt(snapshot.Store, snapshot.ObservedAt),
        UpdatedAt = timeProvider.GetUtcNow(),
    };

    private DateTimeOffset ObservedAt(Store storeOfSnapshot, DateTimeOffset? observedAt)
    {
        if (observedAt is { } value)
        {
            return value;
        }

        EntitlementsLog.ObservedAtMissing(logger, storeOfSnapshot);
        return timeProvider.GetUtcNow();
    }

    /// <param name="incoming">The snapshot as a grant with the <see cref="Unbound"/> subject.</param>
    /// <param name="binding">The subject and its token; <see langword="null"/> for <c>RefreshAsync</c>.</param>
    /// <param name="ct">Cancels the call.</param>
    private async Task<ApplyResult> ApplyCoreAsync(StoreGrant incoming, Binding? binding, CancellationToken ct)
    {
        if (incoming.StoreKey.Length == 0)
        {
            return Reject(incoming, ApplyOutcome.MissingStoreKey);
        }

        var now = timeProvider.GetUtcNow();
        var stored = await store.FindStoreGrantAsync(incoming.Store, incoming.StoreKey, ct).ConfigureAwait(false);
        if (binding is null)
        {
            // RefreshAsync: the subject of the stored grant, else of the linked old purchase (Google Play:
            // the new purchase belongs to the owner of the old one).
            var owner = stored;
            if (owner is null && !string.IsNullOrEmpty(incoming.LinkedStoreKey))
            {
                owner = await store.FindStoreGrantAsync(incoming.Store, incoming.LinkedStoreKey, ct).ConfigureAwait(false);
            }

            if (owner is null)
            {
                return Reject(incoming, ApplyOutcome.NotBound);
            }

            binding = new Binding(owner.Subject, owner.AccountToken);
        }

        if (stored is not null && !incoming.GrantsAccess(now))
        {
            return await StoreRemovalAsync(incoming, stored, binding, now, ct).ConfigureAwait(false);
        }

        if (!options.Value.AcceptedEnvironments.Includes(incoming.Environment))
        {
            return Reject(incoming, ApplyOutcome.EnvironmentNotAccepted);
        }

        if (CheckToken(incoming, binding) is { } tokenIssue)
        {
            return Reject(incoming, tokenIssue);
        }

        return await WriteAsync(incoming with { Subject = binding.Subject }, now, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A snapshot that removes access always lands under the stored owner: a token check must never keep
    /// access alive (the App Store can change the account token after a purchase). The environment is
    /// not checked: the stored grant was accepted before.
    /// </summary>
    private async Task<ApplyResult> StoreRemovalAsync(StoreGrant incoming, StoreGrant stored, Binding binding, DateTimeOffset now, CancellationToken ct)
    {
        var issue = stored.Subject != binding.Subject ? ApplyOutcome.BoundToOtherSubject : CheckToken(incoming, binding);

        // A token that failed the check does not replace the stored one, so later checks still use the bound token.
        var removal = incoming with
        {
            Subject = stored.Subject,
            AccountToken = issue is null ? incoming.AccountToken : stored.AccountToken,
        };
        var result = await WriteAsync(removal, now, ct).ConfigureAwait(false);
        var otherSubject = issue == ApplyOutcome.BoundToOtherSubject;
        if (otherSubject && result.Outcome != ApplyOutcome.Applied)
        {
            // Nothing was stored for this caller: report the binding, never the owner's grant.
            return Reject(incoming, ApplyOutcome.BoundToOtherSubject);
        }

        if (issue is null || result.Outcome != ApplyOutcome.Applied)
        {
            return result;
        }

        EntitlementsLog.RemovalStoredWithBindingIssue(logger, incoming.Store, incoming.Environment, issue.Value);

        // The grant of another subject (its subject and account token) is not returned to this caller.
        return result with { Grant = otherSubject ? null : result.Grant, BindingIssue = issue };
    }

    private ApplyOutcome? CheckToken(StoreGrant incoming, Binding binding) =>
        options.Value.RequireAccountToken ? AccountTokens.Check(incoming.AccountToken, binding.AccountToken) : null;

    private async Task<ApplyResult> WriteAsync(StoreGrant grant, DateTimeOffset now, CancellationToken ct)
    {
        var write = await store.ApplyStoreGrantAsync(grant, ct).ConfigureAwait(false);
        var outcome = write switch
        {
            StoreGrantWriteResult.Inserted or StoreGrantWriteResult.Updated => ApplyOutcome.Applied,
            StoreGrantWriteResult.Stale => ApplyOutcome.Stale,
            StoreGrantWriteResult.BoundToOtherSubject => ApplyOutcome.BoundToOtherSubject,
            _ => throw new InvalidOperationException($"The entitlement store returned an unknown write result {write}."),
        };
        if (outcome == ApplyOutcome.BoundToOtherSubject)
        {
            return Reject(grant, outcome);
        }

        var saved = await store.FindStoreGrantAsync(grant.Store, grant.StoreKey, ct).ConfigureAwait(false) ?? grant;
        var superseded = await SupersedeLinkedAsync(saved, now, ct).ConfigureAwait(false);
        return new ApplyResult(outcome, saved) { SupersededLinked = superseded };
    }

    /// <summary>
    /// Marks the linked old purchase as superseded, only when the stored new grant gives access: an
    /// unpaid, held, paused or expired replacement leaves the old purchase the access it still pays for.
    /// A linked grant of another subject is never changed (the same rule as the upsert: no write for
    /// another owner); it ends through its own snapshots. Runs after a stale write too, so a later
    /// apply retries it.
    /// </summary>
    private async Task<bool> SupersedeLinkedAsync(StoreGrant saved, DateTimeOffset now, CancellationToken ct)
    {
        if (saved.LinkedStoreKey is not { Length: > 0 } linkedKey
            || string.Equals(linkedKey, saved.StoreKey, StringComparison.Ordinal)
            || !saved.GrantsAccess(now))
        {
            return false;
        }

        var linked = await store.FindStoreGrantAsync(saved.Store, linkedKey, ct).ConfigureAwait(false);
        if (linked is null || linked.SupersededBy is not null)
        {
            return false;
        }

        if (linked.Subject != saved.Subject)
        {
            EntitlementsLog.LinkedGrantOfOtherSubject(logger, saved.Store, saved.Environment);
            return false;
        }

        await store.MarkSupersededAsync(saved.Store, linkedKey, saved.StoreKey, ct).ConfigureAwait(false);
        EntitlementsLog.LinkedGrantSuperseded(logger, saved.Store, saved.Environment);
        return true;
    }

    private ApplyResult Reject(StoreGrant incoming, ApplyOutcome outcome)
    {
        EntitlementsLog.SnapshotNotApplied(logger, incoming.Store, incoming.Environment, outcome);
        return new ApplyResult(outcome, null);
    }

    /// <summary>The subject that a snapshot must bind to, and the account token of that subject.</summary>
    private sealed record Binding(EntitlementSubject Subject, string? AccountToken);
}
