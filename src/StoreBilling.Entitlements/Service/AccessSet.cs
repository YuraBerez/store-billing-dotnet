using System.Collections.Frozen;

namespace StoreBilling.Entitlements;

/// <summary>An entitlement that a subject holds at one moment, with the grants that give it.</summary>
/// <param name="Key">The entitlement key.</param>
public sealed record ActiveEntitlement(string Key)
{
    /// <summary>
    /// The latest end of all sources. <see langword="null"/> when a source has no known end: a
    /// one-time purchase, a subscription without <see cref="StoreGrant.ExpiresAt"/>, a grace period
    /// without <see cref="StoreGrant.GracePeriodEndsAt"/>, or a manual grant without
    /// <see cref="ManualGrant.EndsAt"/>. A store-sourced end can move when the store renews or
    /// extends the period; it is not a promise.
    /// </summary>
    public DateTimeOffset? EndsAt { get; init; }

    /// <summary>The store grants that give the entitlement.</summary>
    public IReadOnlyList<StoreGrant> StoreSources { get; init; } = [];

    /// <summary>The manual grants that give the entitlement.</summary>
    public IReadOnlyList<ManualGrant> ManualSources { get; init; } = [];
}

/// <summary>
/// The access of a subject at <paramref name="EvaluatedAt"/>, computed from the stored grants and
/// the catalog. Do not cache it across requests: a refund or a revoke must end access at once.
/// </summary>
/// <param name="Subject">The subject.</param>
/// <param name="EvaluatedAt">The moment of the check.</param>
public sealed record AccessSet(EntitlementSubject Subject, DateTimeOffset EvaluatedAt)
{
    /// <summary>The active entitlements, ordered by key.</summary>
    public IReadOnlyList<ActiveEntitlement> Entitlements { get; init; } = [];

    /// <summary>The features of the active entitlements.</summary>
    public IReadOnlySet<string> Features { get; init; } = FrozenSet<string>.Empty;

    /// <summary>Keys of active manual grants that are not in the catalog. They give nothing.</summary>
    public IReadOnlySet<string> UnknownEntitlementKeys { get; init; } = FrozenSet<string>.Empty;

    /// <summary>Returns <see langword="true"/> when the subject has the feature.</summary>
    /// <param name="featureKey">The feature key.</param>
    public bool HasFeature(string featureKey)
    {
        ArgumentNullException.ThrowIfNull(featureKey);
        return Features.Contains(featureKey);
    }

    /// <summary>Returns <see langword="true"/> when the subject has the entitlement.</summary>
    /// <param name="entitlementKey">The entitlement key.</param>
    public bool HasEntitlement(string entitlementKey)
    {
        ArgumentNullException.ThrowIfNull(entitlementKey);
        return Entitlements.Any(e => string.Equals(e.Key, entitlementKey, StringComparison.Ordinal));
    }
}

/// <summary>A request for a manual grant.</summary>
/// <param name="Subject">Who gets the entitlement.</param>
/// <param name="EntitlementKey">The entitlement key; it must be in the catalog.</param>
/// <param name="Reason">Why. Not empty, at most <see cref="MaxReasonLength"/> characters.</param>
/// <param name="GrantedBy">Who gives it: an actor identifier that the host defines.</param>
public sealed record ManualGrantRequest(EntitlementSubject Subject, string EntitlementKey, string Reason, string GrantedBy)
{
    /// <summary>
    /// The most characters of a grant reason and a revoke reason (500). A constant, so a form model can
    /// use it, for example in <c>[StringLength(ManualGrantRequest.MaxReasonLength)]</c>.
    /// </summary>
    public const int MaxReasonLength = 500;

    /// <summary>The start of the window; <see langword="null"/> is now.</summary>
    public DateTimeOffset? StartsAt { get; init; }

    /// <summary>The end of the window (exclusive), after the start; <see langword="null"/> is no end.</summary>
    public DateTimeOffset? EndsAt { get; init; }
}
