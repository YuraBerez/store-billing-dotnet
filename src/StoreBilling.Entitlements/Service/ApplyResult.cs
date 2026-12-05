namespace StoreBilling.Entitlements;

/// <summary>The outcome of <c>ApplyAsync</c> or <c>RefreshAsync</c>.</summary>
public enum ApplyOutcome
{
    /// <summary>The snapshot is stored (inserted or updated).</summary>
    Applied,

    /// <summary>An equal or newer snapshot of the grant is already stored. Nothing changed.</summary>
    Stale,

    /// <summary>
    /// <c>RefreshAsync</c> only: no grant is stored for the snapshot, and no stored grant of its
    /// linked purchase gives a subject. Find the subject (for example, from the account token) and
    /// call <c>ApplyAsync</c>.
    /// </summary>
    NotBound,

    /// <summary>The snapshot or the subject has no account token, so the purchase binds to nobody.</summary>
    AccountTokenMissing,

    /// <summary>The account token of the snapshot is not the token of the subject.</summary>
    AccountTokenMismatch,

    /// <summary>The purchase is stored for another subject. One purchase gives access to one subject.</summary>
    BoundToOtherSubject,

    /// <summary>The environment of the snapshot is not in <see cref="EntitlementOptions.AcceptedEnvironments"/>.</summary>
    EnvironmentNotAccepted,

    /// <summary>A purchase snapshot has no purchase token and no transaction identifier.</summary>
    MissingStoreKey,
}

/// <summary>The result of <c>ApplyAsync</c> or <c>RefreshAsync</c>.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="Grant">
/// The stored grant after the call when <see cref="Succeeded"/>; otherwise <see langword="null"/>. Also
/// <see langword="null"/> when <see cref="BindingIssue"/> is <see cref="ApplyOutcome.BoundToOtherSubject"/>:
/// the grant of another subject is never returned.
/// </param>
public sealed record ApplyResult(ApplyOutcome Outcome, StoreGrant? Grant)
{
    /// <summary>
    /// <see langword="true"/> for <see cref="ApplyOutcome.Applied"/> and <see cref="ApplyOutcome.Stale"/>:
    /// the store has this or a newer state, so a Google Play purchase can be acknowledged.
    /// </summary>
    public bool Succeeded => Outcome is ApplyOutcome.Applied or ApplyOutcome.Stale;

    /// <summary>
    /// Set when a snapshot that removes access was stored although a binding check failed:
    /// <see cref="ApplyOutcome.AccountTokenMissing"/>, <see cref="ApplyOutcome.AccountTokenMismatch"/>
    /// or <see cref="ApplyOutcome.BoundToOtherSubject"/>. A binding check only stops a grant; it never
    /// keeps access alive. Treat a result with a binding issue as a refusal for the caller: the
    /// purchase gives the caller nothing. When a removal from another subject is stale (nothing is
    /// stored), the outcome is <see cref="ApplyOutcome.BoundToOtherSubject"/>.
    /// </summary>
    public ApplyOutcome? BindingIssue { get; init; }

    /// <summary>
    /// <see langword="true"/> when this call marked the linked old purchase as superseded. A linked
    /// purchase of another subject is never superseded (log event 6008).
    /// </summary>
    public bool SupersededLinked { get; init; }
}
