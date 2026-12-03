namespace StoreBilling.AppStore.Verification;

/// <summary>The protected header of an App Store JWS.</summary>
internal sealed record JwsHeader
{
    public string? Alg { get; init; }

    public IReadOnlyList<string>? X5c { get; init; }
}

/// <summary>
/// The app identity fields of a notification block other than <c>data</c>: <c>summary</c>,
/// <c>appData</c>, <c>externalPurchaseToken</c> and <c>unclaimInfo</c>.
/// </summary>
internal sealed record NotificationBlockIdentity
{
    public long? AppAppleId { get; init; }

    public string? BundleId { get; init; }

    public string? Environment { get; init; }

    /// <summary>Only in <c>externalPurchaseToken</c>, which has no <c>environment</c> field.</summary>
    public string? ExternalPurchaseId { get; init; }
}
