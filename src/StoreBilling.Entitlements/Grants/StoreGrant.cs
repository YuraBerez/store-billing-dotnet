using System.Text;

namespace StoreBilling.Entitlements;

/// <summary>The kind of a store grant.</summary>
public enum GrantKind
{
    /// <summary>A subscription (<see cref="SubscriptionSnapshot"/>).</summary>
    Subscription,

    /// <summary>A one-time purchase (<see cref="PurchaseSnapshot"/>).</summary>
    Purchase,
}

/// <summary>
/// One store subscription or purchase, bound to one subject. The fields come from the last applied
/// snapshot. The grant keeps line items, not entitlement keys: the catalog is applied at read time.
/// <see cref="object.ToString"/> does not show Google Play purchase tokens or the account token.
/// </summary>
public sealed record StoreGrant
{
    /// <summary>The store.</summary>
    public required Store Store { get; init; }

    /// <summary>The store environment.</summary>
    public required StoreEnvironment Environment { get; init; }

    /// <summary>Subscription or one-time purchase.</summary>
    public required GrantKind Kind { get; init; }

    /// <summary>
    /// The key of the grant in its store: <see cref="SubscriptionSnapshot.SubscriptionId"/>, or
    /// <see cref="PurchaseSnapshot.PurchaseToken"/> (else <see cref="PurchaseSnapshot.TransactionId"/>).
    /// Unique together with <see cref="Store"/>.
    /// </summary>
    public required string StoreKey { get; init; }

    /// <summary>The subject that holds the grant. A store never changes it on an update.</summary>
    public required EntitlementSubject Subject { get; init; }

    /// <summary>The account token of the last snapshot, if any.</summary>
    public string? AccountToken { get; init; }

    /// <summary>The line items of the last snapshot.</summary>
    public required IReadOnlyList<LineItem> Items { get; init; }

    /// <summary>The subscription state, for <see cref="GrantKind.Subscription"/>.</summary>
    public SubscriptionStatus? SubscriptionStatus { get; init; }

    /// <summary>The purchase state, for <see cref="GrantKind.Purchase"/>.</summary>
    public PurchaseState? PurchaseState { get; init; }

    /// <summary>The end of the current period of a subscription, if known.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>The end of the grace period of a subscription, if it is in one.</summary>
    public DateTimeOffset? GracePeriodEndsAt { get; init; }

    /// <summary>The <see cref="SubscriptionSnapshot.LinkedPurchaseToken"/> of the last snapshot.</summary>
    public string? LinkedStoreKey { get; init; }

    /// <summary>The <see cref="StoreKey"/> of the purchase that replaced this one. A store never clears it.</summary>
    public string? SupersededBy { get; init; }

    /// <summary>
    /// The <see cref="SubscriptionChain.ChainId"/> of a subscription grant. A store that records the
    /// event history sets it on the first write and never changes it; <see langword="null"/> for a
    /// purchase, and for a subscription that a store without the history wrote.
    /// </summary>
    public string? ChainId { get; init; }

    /// <summary>The <see cref="SubscriptionSnapshot.AutoRenews"/> of the last snapshot; <see langword="null"/> when not known (a grant stored before the event history).</summary>
    public bool? AutoRenews { get; init; }

    /// <summary>The <see cref="SubscriptionSnapshot.OfferType"/> of the last snapshot; <see langword="null"/> when not known.</summary>
    public OfferType? OfferType { get; init; }

    /// <summary>The <see cref="SubscriptionSnapshot.IsFreeTrial"/> of the last snapshot; <see langword="null"/> when not known.</summary>
    public bool? IsFreeTrial { get; init; }

    /// <summary>The <see cref="SubscriptionSnapshot.StartedAt"/> of the last snapshot, if known.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>When the store state of the last snapshot was observed. A store keeps the newest.</summary>
    public required DateTimeOffset ObservedAt { get; init; }

    /// <summary>When the grant was last written.</summary>
    public required DateTimeOffset UpdatedAt { get; init; }

    /// <summary>
    /// Returns <see langword="true"/> when the grant gives access at <paramref name="now"/>: it is not
    /// superseded, and it is an <see cref="SubscriptionStatus.Active"/> subscription before
    /// <see cref="ExpiresAt"/>, a subscription in <see cref="SubscriptionStatus.GracePeriod"/> before
    /// <see cref="GracePeriodEndsAt"/>, or a <see cref="PurchaseState.Purchased"/> purchase.
    /// </summary>
    /// <param name="now">The moment to check.</param>
    public bool GrantsAccess(DateTimeOffset now) => SupersededBy is null && Kind switch
    {
        GrantKind.Subscription => SubscriptionStatus is { } status
            && AccessRules.SubscriptionGrantsAccess(status, ExpiresAt, GracePeriodEndsAt, now),
        GrantKind.Purchase => PurchaseState == global::StoreBilling.PurchaseState.Purchased,
        _ => false,
    };

    private bool PrintMembers(StringBuilder builder)
    {
        var hide = Store == Store.GooglePlay;
        builder.Append("Store = ").Append(Store)
            .Append(", Environment = ").Append(Environment)
            .Append(", Kind = ").Append(Kind)
            .Append(", StoreKey = ").Append(hide ? "***" : StoreKey)
            .Append(", Subject = ").Append(Subject)
            .Append(", Items = ").Append(Items?.Count ?? 0)
            .Append(", SubscriptionStatus = ").Append(SubscriptionStatus)
            .Append(", PurchaseState = ").Append(PurchaseState)
            .Append(", ExpiresAt = ").Append(ExpiresAt)
            .Append(", LinkedStoreKey = ").Append(Mask(LinkedStoreKey, hide))
            .Append(", SupersededBy = ").Append(Mask(SupersededBy, hide))
            .Append(", ChainId = ").Append(Mask(ChainId, hide))
            .Append(", AutoRenews = ").Append(AutoRenews)
            .Append(", OfferType = ").Append(OfferType)
            .Append(", IsFreeTrial = ").Append(IsFreeTrial)
            .Append(", ObservedAt = ").Append(ObservedAt);
        return true;
    }

    private static string? Mask(string? value, bool hide) => value is null ? "null" : hide ? "***" : value;
}
