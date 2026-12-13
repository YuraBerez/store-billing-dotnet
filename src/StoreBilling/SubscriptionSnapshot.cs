using System.Text;

namespace StoreBilling;

/// <summary>A store-neutral view of one subscription at one point in time.</summary>
public sealed record SubscriptionSnapshot
{
    /// <summary>The store that sold the subscription.</summary>
    public required Store Store { get; init; }

    /// <summary>The environment the purchase comes from.</summary>
    public required StoreEnvironment Environment { get; init; }

    /// <summary>
    /// Stable subscription identifier: App Store original transaction ID or Google Play purchase token.
    /// <see cref="object.ToString"/> does not show a Google Play purchase token.
    /// </summary>
    public required string SubscriptionId { get; init; }

    /// <summary>
    /// The store product identifiers in the subscription. Grant access from this list, never from
    /// <see cref="PurchaseProof.ProductId"/>.
    /// </summary>
    public required IReadOnlyList<string> ProductIds { get; init; }

    /// <summary>The subscription state.</summary>
    public required SubscriptionStatus Status { get; init; }

    /// <summary>The end of the current period, if known.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>The end of the grace period, if the subscription is in one.</summary>
    public DateTimeOffset? GracePeriodEndsAt { get; init; }

    /// <summary>Whether the subscription renews at the end of the period.</summary>
    public bool AutoRenews { get; init; }

    /// <summary>The account identifier the app attached to the purchase, if any.</summary>
    public string? AccountToken { get; init; }

    /// <summary>The previous purchase token after an upgrade, downgrade or resubscription (Google Play). <see cref="object.ToString"/> does not show it.</summary>
    public string? LinkedPurchaseToken { get; init; }

    /// <summary>Whether the purchase is acknowledged. Always <see langword="true"/> for the App Store.</summary>
    public bool IsAcknowledged { get; init; } = true;

    /// <summary>The identifier of the latest transaction, if known.</summary>
    public string? LatestTransactionId { get; init; }

    /// <summary>When the subscription started, if known.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>The product the subscription renews to, if it differs from the current one.</summary>
    public string? RenewalProductId { get; init; }

    /// <summary>The kind of offer applied.</summary>
    public OfferType OfferType { get; init; }

    /// <summary>
    /// Whether the current period is a free trial: App Store <c>offerDiscountType</c>
    /// <c>FREE_TRIAL</c>, Google Play offer phase <c>freeTrial</c>, Stripe status <c>trialing</c>. A paid
    /// introductory price is <see cref="OfferType.Introductory"/> but not a free trial.
    /// </summary>
    public bool IsFreeTrial { get; init; }

    /// <summary>The price of the latest period in <see cref="Currency"/>, if known.</summary>
    public decimal? Price { get; init; }

    /// <summary>The ISO 4217 currency code of <see cref="Price"/>, if known.</summary>
    public string? Currency { get; init; }

    /// <summary>How the account owns the subscription.</summary>
    public Ownership Ownership { get; init; }

    /// <summary>Why the store revoked the subscription, if it did.</summary>
    public RevocationReason RevocationReason { get; init; }

    /// <summary>
    /// The items of the subscription. Empty when the store mapping does not fill it. App Store: one
    /// item. Google Play: one item for each subscription line item, with the base plan and the
    /// expiry time of the item. Record equality compares this list by reference, like
    /// <see cref="ProductIds"/>.
    /// </summary>
    public IReadOnlyList<LineItem> LineItems { get; init; } = [];

    /// <summary>
    /// When the store state was observed: the clock time just before the store API call that
    /// returned the state (a lower bound of the time the store built it), or the signed date of the
    /// notification for a snapshot taken from a signed App Store notification. <see langword="null"/> for a snapshot that the host builds itself. Use it to
    /// keep the newest of two snapshots of one subscription. It is part of record equality.
    /// </summary>
    public DateTimeOffset? ObservedAt { get; init; }

    /// <summary>Returns <see langword="true"/> when the store grants access at <paramref name="now"/>.</summary>
    /// <param name="now">The moment to check.</param>
    public bool GrantsAccess(DateTimeOffset now) => Status switch
    {
        SubscriptionStatus.Active => ExpiresAt is null || ExpiresAt > now,
        SubscriptionStatus.GracePeriod => GracePeriodEndsAt is null || GracePeriodEndsAt > now,
        _ => false,
    };

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Store = ").Append(Store)
            .Append(", Environment = ").Append(Environment)
            .Append(", SubscriptionId = ").Append(Store == Store.GooglePlay ? "***" : SubscriptionId)
            .Append(", ProductIds = ").Append(string.Join('|', ProductIds))
            .Append(", Status = ").Append(Status)
            .Append(", ExpiresAt = ").Append(ExpiresAt)
            .Append(", AutoRenews = ").Append(AutoRenews)
            .Append(", LinkedPurchaseToken = ").Append(LinkedPurchaseToken is null ? "null" : "***");
        return true;
    }
}
