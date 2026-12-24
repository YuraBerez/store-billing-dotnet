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

    /// <summary>
    /// Reads one event from the Paddle event stream and resolves the current state: <see cref="PaddleNotification.Subscription"/>
    /// or <see cref="PaddleNotification.Purchase"/> (the state now, not the state at the time of the event). Use it in a worker.
    /// </summary>
    /// <param name="eventId">The event ID (<c>evt_…</c>), as <see cref="StoreNotification.NotificationId"/>.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <exception cref="StoreApiException">The API call failed, or the event is not in the stream (status 404; Paddle keeps events 90 days).</exception>
    Task<PaddleNotification> GetEventAsync(string eventId, CancellationToken ct = default);

    /// <summary>
    /// Lists events from the event stream, oldest first, for recovery after an outage. The notifications carry no state:
    /// put each <see cref="StoreNotification.NotificationId"/> in your inbox and resolve them with <see cref="GetEventAsync"/>.
    /// </summary>
    /// <param name="since">The earliest time the event occurred. Paddle keeps events for 90 days.</param>
    /// <param name="types">Event types (at most 50), or <see langword="null"/> for all.</param>
    /// <param name="ct">The cancellation token.</param>
    IAsyncEnumerable<PaddleNotification> ListEventsAsync(DateTimeOffset since, IReadOnlyCollection<string>? types = null, CancellationToken ct = default);
}
