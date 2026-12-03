namespace StoreBilling.AppStore;

/// <summary>Verifies and parses App Store Server Notifications V2.</summary>
public interface IAppStoreNotificationParser
{
    /// <summary>Verifies the <c>signedPayload</c> of a notification and the signed data inside it.</summary>
    /// <param name="signedPayload">The value of <c>signedPayload</c> in the request body.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The verified notification.</returns>
    /// <exception cref="SignatureVerificationException">The notification or the signed data inside it failed a check.</exception>
    /// <exception cref="StoreApiException">An online revocation check did not complete (transient).</exception>
    Task<AppStoreNotification> ParseAsync(string signedPayload, CancellationToken ct = default);
}
