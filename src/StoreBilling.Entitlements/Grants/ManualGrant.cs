namespace StoreBilling.Entitlements;

/// <summary>An entitlement that an operator gave by hand, for a time window.</summary>
public sealed record ManualGrant
{
    /// <summary>The identifier of the grant.</summary>
    public required Guid Id { get; init; }

    /// <summary>The subject that holds the grant.</summary>
    public required EntitlementSubject Subject { get; init; }

    /// <summary>The entitlement key. A key that is no longer in the catalog gives nothing.</summary>
    public required string EntitlementKey { get; init; }

    /// <summary>The start of the window (inclusive).</summary>
    public required DateTimeOffset StartsAt { get; init; }

    /// <summary>The end of the window (exclusive). <see langword="null"/>: no end.</summary>
    public DateTimeOffset? EndsAt { get; init; }

    /// <summary>Why the grant was given. Not empty, at most <see cref="ManualGrantRequest.MaxReasonLength"/> characters.</summary>
    public required string Reason { get; init; }

    /// <summary>Who gave the grant: an actor identifier that the host defines.</summary>
    public required string GrantedBy { get; init; }

    /// <summary>When the grant was given.</summary>
    public required DateTimeOffset GrantedAt { get; init; }

    /// <summary>When the grant was revoked, if it was.</summary>
    public DateTimeOffset? RevokedAt { get; init; }

    /// <summary>Who revoked the grant, if someone did.</summary>
    public string? RevokedBy { get; init; }

    /// <summary>Why the grant was revoked, if a reason was given.</summary>
    public string? RevokeReason { get; init; }

    /// <summary>
    /// Returns <see langword="true"/> when the grant is not revoked and <paramref name="now"/> is in
    /// the window: <see cref="StartsAt"/> &lt;= now &lt; <see cref="EndsAt"/>.
    /// </summary>
    /// <param name="now">The moment to check.</param>
    public bool IsActive(DateTimeOffset now) =>
        RevokedAt is null && StartsAt <= now && (EndsAt is null || now < EndsAt);
}

/// <summary>The grants of one subject that can give access at one moment.</summary>
/// <param name="StoreGrants">The store grants.</param>
/// <param name="ManualGrants">The manual grants.</param>
public sealed record ActiveGrants(IReadOnlyList<StoreGrant> StoreGrants, IReadOnlyList<ManualGrant> ManualGrants);
