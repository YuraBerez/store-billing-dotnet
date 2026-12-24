namespace StoreBilling.Paddle;

/// <summary>Parses Paddle webhooks into store-neutral notifications.</summary>
public interface IPaddleNotificationParser
{
    /// <summary>
    /// Verifies the <c>Paddle-Signature</c> header and the body, and maps the event to a
    /// <see cref="PaddleNotification"/>. It makes no network call and reads no state; the payload keys are on the
    /// notification. <see cref="StoreNotification.NotificationId"/> is the event ID, the key for your inbox.
    /// </summary>
    /// <param name="body">The raw request body, as received.</param>
    /// <param name="signatureHeader">The <c>Paddle-Signature</c> header value.</param>
    /// <exception cref="SignatureVerificationException">The signature, the timestamp or the body is not valid.</exception>
    PaddleNotification Parse(ReadOnlyMemory<byte> body, string? signatureHeader);
}
