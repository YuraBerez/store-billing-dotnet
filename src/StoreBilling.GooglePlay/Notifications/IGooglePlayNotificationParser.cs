namespace StoreBilling.GooglePlay;

/// <summary>Verifies and parses Google Play Real-time Developer Notifications.</summary>
public interface IGooglePlayNotificationParser
{
    /// <summary>
    /// Parses a Pub/Sub push request. The OIDC token in the <c>Authorization</c> header is verified
    /// before the body is read.
    /// </summary>
    /// <param name="body">The request body (the wrapped Pub/Sub push format). At most 64 KiB.</param>
    /// <param name="authorizationHeader">The value of the <c>Authorization</c> header, or <see langword="null"/>.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The notification.</returns>
    /// <exception cref="SignatureVerificationException">The token, the body or the notification failed a check.</exception>
    /// <exception cref="StoreApiException">The Google signing keys or the purchase state could not be read. Answer with a non-2xx status, so that Pub/Sub sends the message again.</exception>
    /// <exception cref="StoreConfigurationException">The push options or the service account key are not set.</exception>
    Task<GooglePlayNotification> ParsePushAsync(ReadOnlyMemory<byte> body, string? authorizationHeader, CancellationToken ct = default);

    /// <summary>
    /// Parses a message from a Pub/Sub pull subscription. There is no token to verify: the host
    /// trusts its Pub/Sub client.
    /// </summary>
    /// <param name="messageId">The Pub/Sub message ID.</param>
    /// <param name="data">The decoded message data (the notification JSON), as a Pub/Sub pull client gives it. At most 64 KiB.</param>
    /// <param name="publishTime">The time Pub/Sub published the message.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The notification.</returns>
    /// <exception cref="SignatureVerificationException">The notification failed a check.</exception>
    /// <exception cref="StoreApiException">The purchase state could not be read.</exception>
    /// <exception cref="StoreConfigurationException">The service account key is not set.</exception>
    Task<GooglePlayNotification> ParseMessageAsync(string messageId, ReadOnlyMemory<byte> data, DateTimeOffset publishTime, CancellationToken ct = default);
}
