namespace StoreBilling.Entitlements;

/// <summary>
/// The storage operations that <see cref="SubscriptionHistory.ApplyAsync"/> needs. A store implements
/// it over one unit of work: the calls run in one transaction (or under one lock), and
/// <see cref="LockChainAsync"/> holds the chain until the unit of work ends.
/// </summary>
internal interface ISubscriptionHistoryWriter
{
    /// <summary>Reads a grant.</summary>
    Task<StoreGrant?> FindGrantAsync(Store store, string storeKey, CancellationToken ct);

    /// <summary>
    /// Locks the chain until the unit of work ends and returns it, or <see langword="null"/> when no
    /// chain row is stored (a store can create an empty row to lock; <see cref="SaveChainAsync"/>
    /// then fills it and <see cref="DropNewChainAsync"/> removes it).
    /// </summary>
    Task<SubscriptionChain?> LockChainAsync(Store store, StoreEnvironment environment, string chainId, CancellationToken ct);

    /// <summary>The compare-and-set write of <see cref="IEntitlementStore.UpsertStoreGrantAsync"/>.</summary>
    Task<StoreGrantWriteResult> UpsertGrantAsync(StoreGrant grant, CancellationToken ct);

    /// <summary>Writes the chain row and inserts the events (a stored event with the same key is skipped).</summary>
    Task SaveChainAsync(SubscriptionChain chain, IReadOnlyList<SubscriptionEvent> events, CancellationToken ct);

    /// <summary>Removes the empty row that <see cref="LockChainAsync"/> created for a chain that is not stored.</summary>
    Task DropNewChainAsync(Store store, string chainId, CancellationToken ct);

    /// <summary>Sets the chain ID of a stored grant that has none (a grant stored before the history); a stored chain ID stays.</summary>
    Task SetGrantChainAsync(Store store, string storeKey, string chainId, CancellationToken ct);
}

/// <summary>
/// The event history rules for all stores: which chain a grant belongs to, and which events a newer
/// snapshot records. Pure functions plus one flow over <see cref="ISubscriptionHistoryWriter"/>.
/// </summary>
internal static class SubscriptionHistory
{
    /// <summary>How early before the end of a period a store can renew it.</summary>
    private static readonly TimeSpan EarlyRenewal = TimeSpan.FromDays(1);

    /// <summary>
    /// Writes a store grant and records its events. A purchase records nothing. Lock order: the chain
    /// of the linked grant (Google Play), then the chain of the grant; a link points only to an older
    /// token, so the order has no cycle. A write that the compare-and-set rejects records nothing.
    /// </summary>
    public static async Task<StoreGrantWriteResult> ApplyAsync(ISubscriptionHistoryWriter writer, StoreGrant incoming, CancellationToken ct)
    {
        if (incoming.Kind != GrantKind.Subscription)
        {
            return await writer.UpsertGrantAsync(incoming with { ChainId = null }, ct).ConfigureAwait(false);
        }

        var stored = await writer.FindGrantAsync(incoming.Store, incoming.StoreKey, ct).ConfigureAwait(false);
        string? chainId = stored?.ChainId;
        SubscriptionChain? chain = null;
        StoreGrant? previousHead = null;
        var locked = false;
        string? newLinkedChain = null;
        string? legacyLinkedKey = null;

        if (chainId is null && LinkedKey(incoming) is { } linkedKey)
        {
            var linked = await writer.FindGrantAsync(incoming.Store, linkedKey, ct).ConfigureAwait(false);
            if (linked is { Kind: GrantKind.Subscription } && linked.Subject == incoming.Subject)
            {
                var linkedChainId = linked.ChainId ?? linked.StoreKey;
                var linkedChain = await writer.LockChainAsync(incoming.Store, linked.Environment, linkedChainId, ct).ConfigureAwait(false);
                newLinkedChain = linkedChain is null ? linkedChainId : null;

                // Read again under the lock: a parallel write of the same new token decides under this lock too.
                stored = await writer.FindGrantAsync(incoming.Store, incoming.StoreKey, ct).ConfigureAwait(false);
                chainId = stored?.ChainId;
                if (chainId is null && StillGivesAccess(linked, linkedChain, incoming.ObservedAt))
                {
                    (chainId, chain, previousHead, locked) = (linkedChainId, linkedChain, linked, true);
                    newLinkedChain = null;
                    legacyLinkedKey = linked.ChainId is null ? linked.StoreKey : null;
                }
            }
        }

        chainId ??= incoming.StoreKey;
        if (newLinkedChain is not null && newLinkedChain != chainId)
        {
            await writer.DropNewChainAsync(incoming.Store, newLinkedChain, ct).ConfigureAwait(false);
        }

        if (!locked)
        {
            chain = await writer.LockChainAsync(incoming.Store, incoming.Environment, chainId, ct).ConfigureAwait(false);
            stored = await writer.FindGrantAsync(incoming.Store, incoming.StoreKey, ct).ConfigureAwait(false);
        }

        // Only a grant that enters the chain now (new, or joined through its link) takes the head.
        if (chain is not null && chain.HeadStoreKey != incoming.StoreKey && (stored is null || locked))
        {
            previousHead = await writer.FindGrantAsync(incoming.Store, chain.HeadStoreKey, ct).ConfigureAwait(false) ?? previousHead;
        }

        var grant = incoming with { ChainId = chainId };
        var change = Compute(stored, chain, previousHead, grant);
        var result = await writer.UpsertGrantAsync(grant, ct).ConfigureAwait(false);
        if (result is not (StoreGrantWriteResult.Inserted or StoreGrantWriteResult.Updated))
        {
            if (chain is null)
            {
                await writer.DropNewChainAsync(incoming.Store, chainId, ct).ConfigureAwait(false);
            }

            return result;
        }

        if (legacyLinkedKey is not null)
        {
            // The old grant joins the chain that it starts, so a later snapshot of it is a non-head snapshot.
            await writer.SetGrantChainAsync(incoming.Store, legacyLinkedKey, chainId, ct).ConfigureAwait(false);
        }

        if (change.Chain is not null)
        {
            await writer.SaveChainAsync(change.Chain, change.Events, ct).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// Google Play only: the linked old grant still gives access at the snapshot time (never the
    /// server clock, so a replay gives the same answer). The end time is
    /// <see cref="StoreGrant.GracePeriodEndsAt"/>, else <see cref="StoreGrant.ExpiresAt"/>.
    /// </summary>
    public static bool StillGivesAccess(StoreGrant linked, SubscriptionChain? linkedChain, DateTimeOffset observedAt) =>
        linked.SubscriptionStatus is SubscriptionStatus.Active or SubscriptionStatus.GracePeriod
        && linkedChain?.EndedAt is null
        && ((linked.GracePeriodEndsAt ?? linked.ExpiresAt) is not { } end || end > observedAt);

    /// <summary>
    /// The chain as of <paramref name="now"/>: an open chain whose head grant gives access only until
    /// a time in the past counts as ended at that time. The old token of a Google Play return after
    /// the end is superseded, so no refresh writes its end event; this rule ends its chain.
    /// </summary>
    public static SubscriptionChain AsOf(SubscriptionChain chain, StoreGrant? head, DateTimeOffset now)
    {
        if (chain.EndedAt is not null
            || head is not { SubscriptionStatus: SubscriptionStatus.Active or SubscriptionStatus.GracePeriod }
            || (head.GracePeriodEndsAt ?? head.ExpiresAt) is not { } end
            || end > now)
        {
            return chain;
        }

        return chain with { EndedAt = end, EndReason = ExpiryReason(chain, head.AutoRenews) };
    }

    /// <summary>The new chain row and the events of a snapshot; <see cref="Change.Chain"/> is <see langword="null"/> when nothing changes.</summary>
    /// <param name="stored">The stored grant of the snapshot, if any.</param>
    /// <param name="chain">The stored chain of <see cref="StoreGrant.ChainId"/> of <paramref name="incoming"/>, if any.</param>
    /// <param name="previousHead">The head grant before a new grant joins the chain, if any; only a grant that enters the chain now has one.</param>
    /// <param name="incoming">The grant of the snapshot, with its chain ID.</param>
    public static Change Compute(StoreGrant? stored, SubscriptionChain? chain, StoreGrant? previousHead, StoreGrant incoming)
    {
        var chainId = incoming.ChainId!;
        var enters = stored is null || (stored.ChainId is null && previousHead is not null);
        if (chain is not null && chain.HeadStoreKey != incoming.StoreKey && !enters)
        {
            // Not the head, with or without a stored chain ID: the grant changes, the chain does not
            // (an upgraded old token that expires is not churn, and it never takes the head back).
            return new Change([], null);
        }

        var events = new List<SubscriptionEvent>();
        var joins = stored is null && previousHead is not null;
        StoreGrant before;
        if (chain is null && stored is null && previousHead is null)
        {
            var startedAt = incoming.StartedAt ?? incoming.ObservedAt;
            events.Add(Event(incoming, SubscriptionEventType.Started, startedAt));
            chain = new SubscriptionChain
            {
                Store = incoming.Store,
                Environment = incoming.Environment,
                ChainId = chainId,
                HeadStoreKey = incoming.StoreKey,
                StartedAt = startedAt,
                FirstOfferType = incoming.OfferType ?? OfferType.None,
                FirstIsFreeTrial = incoming.IsFreeTrial ?? false,
                AutoRenewOffAt = incoming.AutoRenews == false ? incoming.ObservedAt : null,
            };
            before = Baseline(incoming);
        }
        else
        {
            chain ??= new SubscriptionChain
            {
                Store = incoming.Store,
                Environment = incoming.Environment,
                ChainId = chainId,
                HeadStoreKey = incoming.StoreKey,
                StartedAt = (joins ? previousHead : stored)?.StartedAt ?? (joins ? null : incoming.StartedAt),
                IsLegacy = true,
            };
            before = (joins ? previousHead : stored) ?? Baseline(incoming);
            chain = chain with { HeadStoreKey = incoming.StoreKey };
        }

        chain = Diff(before, incoming, chain, joins, events);
        if (events.Count > 0)
        {
            var last = events.Max(e => e.OccurredAt);
            chain = chain with { LastEventAt = chain.LastEventAt is { } previous && previous > last ? previous : last };
        }

        return new Change(events, chain);
    }

    private static SubscriptionChain Diff(StoreGrant before, StoreGrant incoming, SubscriptionChain chain, bool joins, List<SubscriptionEvent> events)
    {
        var (was, now) = (before.SubscriptionStatus, incoming.SubscriptionStatus);
        var observed = incoming.ObservedAt;
        var resubscribed = false;

        if (!joins && (chain.EndedAt is not null || Ended(was)) && GivesAccess(now))
        {
            events.Add(Event(incoming, SubscriptionEventType.Resubscribed, observed));
            chain = chain with
            {
                EndedAt = null,
                EndReason = null,
                AutoRenewOffAt = incoming.AutoRenews == false ? observed : null,
            };
            resubscribed = true;
        }

        var failing = was is SubscriptionStatus.GracePeriod or SubscriptionStatus.OnHold;
        if (!joins && now == SubscriptionStatus.Active && failing)
        {
            events.Add(Event(incoming, SubscriptionEventType.Recovered, observed));
        }

        var planChanged = before.ChainId is not null && before.Items.Count > 0 && !Plans(before).SetEquals(Plans(incoming));

        // A plan change that moves the end before the old period ends (an upgrade, a reset period) is
        // not a renewal. A renewal can come up to one day before the end (App Store early renewal).
        if (!joins && !resubscribed && now == SubscriptionStatus.Active
            && (was == SubscriptionStatus.Active || failing)
            && before.ExpiresAt is { } previousEnd && incoming.ExpiresAt > previousEnd
            && !(planChanged && previousEnd > observed + EarlyRenewal))
        {
            events.Add(Event(incoming, SubscriptionEventType.Renewed, previousEnd));
        }

        // Null is unknown (a grant stored before the history): no flip and no plan event.
        if (!resubscribed && !Ended(now) && before.AutoRenews is { } renewed && incoming.AutoRenews is { } renews && renewed != renews)
        {
            events.Add(Event(incoming, renews ? SubscriptionEventType.AutoRenewEnabled : SubscriptionEventType.AutoRenewDisabled, observed));
            chain = chain with { AutoRenewOffAt = renews ? null : observed };
        }

        if (planChanged)
        {
            events.Add(Event(incoming, SubscriptionEventType.PlanChanged, observed));
        }

        if (was == now)
        {
            return chain;
        }

        switch (now)
        {
            case SubscriptionStatus.GracePeriod:
                events.Add(Event(incoming, SubscriptionEventType.GracePeriodEntered, before.ExpiresAt ?? incoming.ExpiresAt ?? observed));
                break;
            case SubscriptionStatus.OnHold:
                var lostAt = (was == SubscriptionStatus.GracePeriod ? before.GracePeriodEndsAt : null) ?? before.ExpiresAt ?? observed;
                events.Add(Event(incoming, SubscriptionEventType.OnHold, lostAt));
                break;
            case SubscriptionStatus.Expired when !Ended(was):
                var endedAt = (failing ? before.GracePeriodEndsAt : null) ?? incoming.GracePeriodEndsAt ?? incoming.ExpiresAt ?? observed;
                chain = End(chain, incoming, SubscriptionEventType.Expired, endedAt, ExpiryReason(chain, before.AutoRenews), events);
                break;
            case SubscriptionStatus.Refunded:
                chain = End(chain, incoming, SubscriptionEventType.Refunded, observed, SubscriptionEndReason.Refunded, events);
                break;
            case SubscriptionStatus.Revoked:
                chain = End(chain, incoming, SubscriptionEventType.Revoked, observed, SubscriptionEndReason.Revoked, events);
                break;
            default:
                break;
        }

        return chain;
    }

    private static SubscriptionChain End(SubscriptionChain chain, StoreGrant incoming, SubscriptionEventType type, DateTimeOffset at, SubscriptionEndReason reason, List<SubscriptionEvent> events)
    {
        events.Add(Event(incoming, type, at) with { EndReason = reason });
        return chain.EndedAt is null ? chain with { EndedAt = at, EndReason = reason } : chain;
    }

    private static SubscriptionEndReason ExpiryReason(SubscriptionChain chain, bool? autoRenews) =>
        chain.AutoRenewOffAt is not null ? SubscriptionEndReason.Cancelled
        : autoRenews switch
        {
            false => SubscriptionEndReason.Cancelled,
            true => SubscriptionEndReason.BillingFailure,
            null => SubscriptionEndReason.Other,
        };

    /// <summary>The state before the first snapshot of a chain: active, with the auto-renew and the plan of the snapshot.</summary>
    private static StoreGrant Baseline(StoreGrant incoming) => incoming with { SubscriptionStatus = SubscriptionStatus.Active, GracePeriodEndsAt = null };

    private static string? LinkedKey(StoreGrant incoming) =>
        incoming.Store == Store.GooglePlay
        && incoming.LinkedStoreKey is { Length: > 0 } key
        && !string.Equals(key, incoming.StoreKey, StringComparison.Ordinal) ? key : null;

    private static bool Ended(SubscriptionStatus? status) =>
        status is SubscriptionStatus.Expired or SubscriptionStatus.Refunded or SubscriptionStatus.Revoked;

    private static bool GivesAccess(SubscriptionStatus? status) =>
        status is SubscriptionStatus.Active or SubscriptionStatus.GracePeriod;

    private static HashSet<(string, string?)> Plans(StoreGrant grant) => [.. grant.Items.Select(i => (i.ProductId, i.PlanId))];

    private static SubscriptionEvent Event(StoreGrant incoming, SubscriptionEventType type, DateTimeOffset occurredAt) => new()
    {
        Store = incoming.Store,
        Environment = incoming.Environment,
        ChainId = incoming.ChainId!,
        Type = type,
        OccurredAt = occurredAt,
        ObservedAt = incoming.ObservedAt,
        OfferType = incoming.OfferType ?? OfferType.None,
        IsFreeTrial = incoming.IsFreeTrial ?? false,
        AutoRenews = incoming.AutoRenews ?? false,
        ExpiresAt = incoming.ExpiresAt,
        ProductId = incoming.Items.Count > 0 ? incoming.Items[0].ProductId : null,
    };

    /// <summary>The result of <see cref="Compute"/>.</summary>
    internal sealed record Change(IReadOnlyList<SubscriptionEvent> Events, SubscriptionChain? Chain);
}
