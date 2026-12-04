namespace StoreBilling.Entitlements;

/// <summary>
/// Access checks and manual grants. Access is computed at read time from the stored grants and the
/// catalog; it is never written or cached. Register it with <c>AddEntitlements</c> (scoped).
/// </summary>
public interface IEntitlementService
{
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
    /// or longer than 500 characters, <see cref="ManualGrantRequest.GrantedBy"/> is empty, or the end
    /// is not after the start.
    /// </exception>
    Task<ManualGrant> GrantAsync(ManualGrantRequest request, CancellationToken ct = default);

    /// <summary>Revokes a manual grant now. Access ends at once.</summary>
    /// <param name="grantId">The grant identifier.</param>
    /// <param name="revokedBy">Who revokes it.</param>
    /// <param name="reason">Why, at most 500 characters.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns><see langword="false"/> when the grant is not stored or is already revoked.</returns>
    Task<bool> RevokeGrantAsync(Guid grantId, string revokedBy, string? reason = null, CancellationToken ct = default);
}
