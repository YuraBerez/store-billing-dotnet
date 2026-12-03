namespace StoreBilling;

/// <summary>A store-neutral view of one subscription at one point in time.</summary>
/// <param name="Store">The store that sold the subscription.</param>
/// <param name="ProductId">The store product identifier.</param>
/// <param name="OriginalTransactionId">App Store original transaction ID or Google Play purchase token.</param>
/// <param name="Status">The subscription state.</param>
/// <param name="ExpiresAt">The end of the current period, if known.</param>
/// <param name="AutoRenews">Whether the subscription renews at the end of the period.</param>
/// <param name="IsSandbox">Whether the purchase comes from a test environment.</param>
public sealed record SubscriptionSnapshot(
    Store Store,
    string ProductId,
    string OriginalTransactionId,
    SubscriptionStatus Status,
    DateTimeOffset? ExpiresAt,
    bool AutoRenews,
    bool IsSandbox)
{
    /// <summary>Returns <see langword="true"/> when the user should have access at <paramref name="now"/>.</summary>
    /// <param name="now">The moment to check.</param>
    public bool GrantsAccess(DateTimeOffset now) => Status switch
    {
        SubscriptionStatus.GracePeriod => true,
        SubscriptionStatus.Active => ExpiresAt is null || ExpiresAt > now,
        _ => false,
    };
}
