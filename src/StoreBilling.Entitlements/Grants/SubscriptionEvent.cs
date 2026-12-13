using System.Text;

namespace StoreBilling.Entitlements;

/// <summary>The type of a <see cref="SubscriptionEvent"/>.</summary>
/// <remarks>New types can be added in minor versions; use a <c>default</c> branch when you switch on this enum.</remarks>
public enum SubscriptionEventType
{
    /// <summary>A new chain: the first snapshot of a subscription.</summary>
    Started,

    /// <summary>A new period started while access stayed (also after a recovery with a new period).</summary>
    Renewed,

    /// <summary>An ended chain gives access again (App Store only: the original transaction ID does not change).</summary>
    Resubscribed,

    /// <summary>Auto-renew changed from on to off.</summary>
    AutoRenewDisabled,

    /// <summary>Auto-renew changed from off to on.</summary>
    AutoRenewEnabled,

    /// <summary>The product changed (an upgrade, a downgrade or a crossgrade).</summary>
    PlanChanged,

    /// <summary>A renewal failed and the store gives a grace period.</summary>
    GracePeriodEntered,

    /// <summary>A renewal failed and access is lost while the store retries. The chain does not end.</summary>
    OnHold,

    /// <summary>The subscription is active again after a grace period or a hold.</summary>
    Recovered,

    /// <summary>The subscription ended at the end of its period. The chain ends.</summary>
    Expired,

    /// <summary>The subscription was refunded. The chain ends.</summary>
    Refunded,

    /// <summary>The store or the developer revoked the subscription. The chain ends.</summary>
    Revoked,
}

/// <summary>Why a <see cref="SubscriptionChain"/> ended.</summary>
/// <remarks>New values can be added in minor versions; use a <c>default</c> branch when you switch on this enum.</remarks>
public enum SubscriptionEndReason
{
    /// <summary>Expired with auto-renew off: the user cancelled.</summary>
    Cancelled,

    /// <summary>Expired with auto-renew on: the renewal payment failed.</summary>
    BillingFailure,

    /// <summary>Refunded.</summary>
    Refunded,

    /// <summary>Revoked.</summary>
    Revoked,

    /// <summary>Ended, and the auto-renew state before the end is not known.</summary>
    Other,
}

/// <summary>
/// One change in the life of a subscription chain, from the difference between the stored grant and
/// a newer snapshot. Append-only. Only <see cref="GrantKind.Subscription"/> grants record events.
/// <see cref="object.ToString"/> does not show a Google Play chain ID (a purchase token).
/// </summary>
public sealed record SubscriptionEvent
{
    /// <summary>The store.</summary>
    public required Store Store { get; init; }

    /// <summary>The store environment.</summary>
    public required StoreEnvironment Environment { get; init; }

    /// <summary>The chain (see <see cref="SubscriptionChain.ChainId"/>).</summary>
    public required string ChainId { get; init; }

    /// <summary>What changed.</summary>
    public required SubscriptionEventType Type { get; init; }

    /// <summary>
    /// When the change happened in the store: the subscription start for <see cref="SubscriptionEventType.Started"/>,
    /// the start of the new period for <see cref="SubscriptionEventType.Renewed"/>, the end of access for
    /// <see cref="SubscriptionEventType.GracePeriodEntered"/>, <see cref="SubscriptionEventType.OnHold"/> and
    /// <see cref="SubscriptionEventType.Expired"/>, else <see cref="ObservedAt"/>.
    /// </summary>
    public required DateTimeOffset OccurredAt { get; init; }

    /// <summary>When the snapshot that recorded the event was observed.</summary>
    public required DateTimeOffset ObservedAt { get; init; }

    /// <summary>The offer of the snapshot.</summary>
    public OfferType OfferType { get; init; }

    /// <summary>Whether the period of the snapshot is a free trial.</summary>
    public bool IsFreeTrial { get; init; }

    /// <summary>The auto-renew state of the snapshot.</summary>
    public bool AutoRenews { get; init; }

    /// <summary>The end of the period of the snapshot, if known.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>The product of the first line item of the snapshot, if any.</summary>
    public string? ProductId { get; init; }

    /// <summary>The end reason, for an event that ends the chain.</summary>
    public SubscriptionEndReason? EndReason { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Store = ").Append(Store)
            .Append(", Environment = ").Append(Environment)
            .Append(", ChainId = ").Append(SubscriptionChain.Mask(Store, ChainId))
            .Append(", Type = ").Append(Type)
            .Append(", OccurredAt = ").Append(OccurredAt)
            .Append(", ObservedAt = ").Append(ObservedAt)
            .Append(", OfferType = ").Append(OfferType)
            .Append(", IsFreeTrial = ").Append(IsFreeTrial)
            .Append(", AutoRenews = ").Append(AutoRenews)
            .Append(", ExpiresAt = ").Append(ExpiresAt)
            .Append(", ProductId = ").Append(ProductId)
            .Append(", EndReason = ").Append(EndReason);
        return true;
    }
}

/// <summary>
/// The summary of one subscription of one subject, from its first start to its final end. App Store:
/// the original transaction ID (a resubscribe keeps it). Google Play: the first purchase token; an
/// upgrade or a crossgrade while the old token still gives access keeps the chain, a new token after
/// the end starts a new chain. Stripe: the subscription ID.
/// <see cref="object.ToString"/> does not show Google Play purchase tokens.
/// </summary>
public sealed record SubscriptionChain
{
    /// <summary>The store.</summary>
    public required Store Store { get; init; }

    /// <summary>The store environment.</summary>
    public required StoreEnvironment Environment { get; init; }

    /// <summary>The chain ID: the store key of the first grant of the chain. Unique together with <see cref="Store"/>.</summary>
    public required string ChainId { get; init; }

    /// <summary>The store key of the newest grant of the chain. Only its snapshots record events.</summary>
    public required string HeadStoreKey { get; init; }

    /// <summary>When the chain started; <see langword="null"/> for a legacy chain without a known start.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>The offer of the first snapshot; <see langword="null"/> for a legacy chain.</summary>
    public OfferType? FirstOfferType { get; init; }

    /// <summary>Whether the first period was a free trial; <see langword="null"/> for a legacy chain.</summary>
    public bool? FirstIsFreeTrial { get; init; }

    /// <summary>When auto-renew was last turned off; <see langword="null"/> while it is on or not known.</summary>
    public DateTimeOffset? AutoRenewOffAt { get; init; }

    /// <summary>When the chain ended; <see langword="null"/> while it is open.</summary>
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>Why the chain ended.</summary>
    public SubscriptionEndReason? EndReason { get; init; }

    /// <summary>The <see cref="SubscriptionEvent.OccurredAt"/> of the last event, if any.</summary>
    public DateTimeOffset? LastEventAt { get; init; }

    /// <summary>
    /// <see langword="true"/> for a chain of a grant that was stored before the event history: it has
    /// no <see cref="SubscriptionEventType.Started"/> event and is never counted as a new subscription.
    /// </summary>
    public bool IsLegacy { get; init; }

    internal static string Mask(Store store, string? value) => value is null ? "null" : store == Store.GooglePlay ? "***" : value;

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Store = ").Append(Store)
            .Append(", Environment = ").Append(Environment)
            .Append(", ChainId = ").Append(Mask(Store, ChainId))
            .Append(", HeadStoreKey = ").Append(Mask(Store, HeadStoreKey))
            .Append(", StartedAt = ").Append(StartedAt)
            .Append(", FirstOfferType = ").Append(FirstOfferType)
            .Append(", FirstIsFreeTrial = ").Append(FirstIsFreeTrial)
            .Append(", AutoRenewOffAt = ").Append(AutoRenewOffAt)
            .Append(", EndedAt = ").Append(EndedAt)
            .Append(", EndReason = ").Append(EndReason)
            .Append(", LastEventAt = ").Append(LastEventAt)
            .Append(", IsLegacy = ").Append(IsLegacy);
        return true;
    }
}
