namespace StoreBilling.Stripe;

/// <summary>The filters of a subscription list for reconciliation.</summary>
public sealed record StripeSubscriptionQuery
{
    /// <summary>Only the subscriptions of this customer (<c>cus_…</c>), or <see langword="null"/> for all customers.</summary>
    public string? CustomerId { get; init; }

    /// <summary>
    /// The Stripe status filter. Default <c>all</c>; <c>ended</c> or one subscription status also work.
    /// Without <c>all</c> or <c>ended</c>, Stripe does not list canceled subscriptions.
    /// </summary>
    public string Status { get; init; } = "all";

    /// <summary>Only subscriptions created at or after this time, or <see langword="null"/>.</summary>
    public DateTimeOffset? CreatedAfter { get; init; }
}
