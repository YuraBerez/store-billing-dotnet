namespace StoreBilling.Entitlements;

/// <summary>
/// Applies store snapshots, checks access and keeps manual grants. Access is computed at read time
/// from the stored grants and the catalog; it is never written or cached. Register it with
/// <c>AddEntitlements</c> (scoped).
/// </summary>
public interface IEntitlementService
{
    /// <summary>
    /// Stores a fresh subscription snapshot for a subject that the host knows: the purchase endpoint
    /// or a verification at app start. Expected results are <see cref="ApplyOutcome"/> values, not
    /// exceptions.
    /// </summary>
    /// <remarks>
    /// A snapshot that gives access is stored only when its environment is accepted, its account token
    /// matches <paramref name="subjectAccountToken"/> (as UUIDs, else ordinal; see
    /// <see cref="EntitlementOptions.RequireAccountToken"/>), and the purchase is not bound to another
    /// subject. A snapshot that removes access from a stored grant (refunded, revoked, expired, on
    /// hold) is always stored under the stored subject; a failed check is reported in
    /// <see cref="ApplyResult.BindingIssue"/>. Only a snapshot with a newer
    /// <see cref="SubscriptionSnapshot.ObservedAt"/> replaces the stored one. When the stored grant
    /// gives access and has a <see cref="SubscriptionSnapshot.LinkedPurchaseToken"/>, the linked old
    /// purchase is superseded.
    /// </remarks>
    /// <param name="snapshot">A fresh snapshot from a verifier or a notification.</param>
    /// <param name="subject">The subject that sent the purchase.</param>
    /// <param name="subjectAccountToken">The account token of the subject.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <exception cref="ArgumentException">The subject, its type or its identifier is empty.</exception>
    Task<ApplyResult> ApplyAsync(SubscriptionSnapshot snapshot, EntitlementSubject subject, string? subjectAccountToken, CancellationToken ct);

    /// <summary>
    /// Stores a fresh one-time purchase snapshot for a subject that the host knows. The key is
    /// <see cref="PurchaseSnapshot.PurchaseToken"/>, else <see cref="PurchaseSnapshot.TransactionId"/>.
    /// Only <see cref="PurchaseState.Purchased"/> gives access. The rules are the rules of the
    /// subscription overload.
    /// </summary>
    /// <param name="snapshot">A fresh snapshot from a verifier or a notification.</param>
    /// <param name="subject">The subject that sent the purchase.</param>
    /// <param name="subjectAccountToken">The account token of the subject.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <exception cref="ArgumentException">The subject, its type or its identifier is empty.</exception>
    Task<ApplyResult> ApplyAsync(PurchaseSnapshot snapshot, EntitlementSubject subject, string? subjectAccountToken, CancellationToken ct);

    /// <summary>
    /// Stores a fresh subscription snapshot in a worker or a reconciliation job, where the subject is
    /// not known. The subject comes from the stored grant, or from the stored grant of
    /// <see cref="SubscriptionSnapshot.LinkedPurchaseToken"/>; the account token is checked against the
    /// token of that grant. Without either grant the result is <see cref="ApplyOutcome.NotBound"/>.
    /// </summary>
    /// <param name="snapshot">A fresh snapshot from a verifier or a notification.</param>
    /// <param name="ct">Cancels the call.</param>
    Task<ApplyResult> RefreshAsync(SubscriptionSnapshot snapshot, CancellationToken ct);

    /// <summary>
    /// Stores a fresh one-time purchase snapshot for a stored grant. Without a stored grant the result
    /// is <see cref="ApplyOutcome.NotBound"/>.
    /// </summary>
    /// <param name="snapshot">A fresh snapshot from a verifier or a notification.</param>
    /// <param name="ct">Cancels the call.</param>
    Task<ApplyResult> RefreshAsync(PurchaseSnapshot snapshot, CancellationToken ct);

    /// <summary>Returns <see langword="true"/> when the subject has the feature.</summary>
    /// <param name="subject">The subject.</param>
    /// <param name="featureKey">The feature key.</param>
    /// <param name="now">The moment to check; <see langword="null"/> is the current time of the <see cref="TimeProvider"/>.</param>
    /// <param name="ct">Cancels the check.</param>
    Task<bool> HasFeatureAsync(EntitlementSubject subject, string featureKey, DateTimeOffset? now = null, CancellationToken ct = default);

    /// <summary>Returns <see langword="true"/> when the subject has the entitlement.</summary>
    /// <param name="subject">The subject.</param>
    /// <param name="entitlementKey">The entitlement key.</param>
    /// <param name="now">The moment to check; <see langword="null"/> is the current time of the <see cref="TimeProvider"/>.</param>
    /// <param name="ct">Cancels the check.</param>
    Task<bool> HasEntitlementAsync(EntitlementSubject subject, string entitlementKey, DateTimeOffset? now = null, CancellationToken ct = default);

    /// <summary>
    /// Returns the entitlements and features of the subject. Use it to check many features in one
    /// request; it reads the store once.
    /// </summary>
    /// <param name="subject">The subject.</param>
    /// <param name="now">The moment to check; <see langword="null"/> is the current time of the <see cref="TimeProvider"/>.</param>
    /// <param name="ct">Cancels the check.</param>
    Task<AccessSet> GetAccessAsync(EntitlementSubject subject, DateTimeOffset? now = null, CancellationToken ct = default);

    /// <summary>
    /// Gives an entitlement by hand. A manual grant never changes a store grant; access is the union.
    /// Audit is the host's job; the grant keeps who and why.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The stored grant.</returns>
    /// <exception cref="ArgumentException">
    /// The subject is empty, the key has a bad format or is not in the catalog, the reason is empty
    /// or longer than <see cref="ManualGrantRequest.MaxReasonLength"/> characters,
    /// <see cref="ManualGrantRequest.GrantedBy"/> is empty, or the end is not after the start.
    /// </exception>
    Task<ManualGrant> GrantAsync(ManualGrantRequest request, CancellationToken ct = default);

    /// <summary>Revokes a manual grant now. Access ends at once.</summary>
    /// <param name="grantId">The grant identifier.</param>
    /// <param name="revokedBy">Who revokes it.</param>
    /// <param name="reason">Why, at most <see cref="ManualGrantRequest.MaxReasonLength"/> characters.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns><see langword="false"/> when the grant is not stored or is already revoked.</returns>
    [Obsolete("Use RevokeGrantAsync(EntitlementSubject, Guid, string, string?, CancellationToken), which checks the owner of the grant. Removed in 2.0.")]
    Task<bool> RevokeGrantAsync(Guid grantId, string revokedBy, string? reason = null, CancellationToken ct = default);

    /// <summary>
    /// Revokes a manual grant now when it belongs to the subject. Access ends at once. Use it in an
    /// admin tool that shows the grants of one subject: a grant identifier of another subject
    /// changes nothing.
    /// </summary>
    /// <param name="subject">The subject that holds the grant.</param>
    /// <param name="grantId">The grant identifier.</param>
    /// <param name="revokedBy">Who revokes it.</param>
    /// <param name="reason">Why, at most <see cref="ManualGrantRequest.MaxReasonLength"/> characters.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>
    /// <see langword="false"/> when the grant is not stored, belongs to another subject or is already
    /// revoked.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The subject is empty, <paramref name="revokedBy"/> is empty, or the reason is too long.
    /// </exception>
    // RS0026 warns about ambiguous calls of overloads with optional parameters. The first parameter
    // types differ (EntitlementSubject, Guid), so no call can match both overloads.
#pragma warning disable RS0026
    Task<bool> RevokeGrantAsync(EntitlementSubject subject, Guid grantId, string revokedBy, string? reason = null, CancellationToken ct = default);
#pragma warning restore RS0026
}
