namespace StoreBilling.Stripe;

/// <summary>Verifies and parses Stripe webhook events, and reads events and their current state from the API.</summary>
public interface IStripeNotificationParser
{
    /// <summary>
    /// Parses a pushed webhook. Checks the signature (<see cref="StripeWebhookVerifier"/>) and returns
    /// the IDs and the kind. It makes no Stripe API call, so the endpoint can store
    /// <see cref="StoreNotification.NotificationId"/> and answer 2xx at once.
    /// </summary>
    /// <param name="body">The raw request body bytes, before any JSON binding. At most 1 MiB.</param>
    /// <param name="signatureHeader">The value of the <c>Stripe-Signature</c> header, or <see langword="null"/>.</param>
    /// <returns>The notification.</returns>
    /// <exception cref="SignatureVerificationException">The signature, the timestamp or the event failed a check. Answer with a 4xx status.</exception>
    StripeNotification Parse(ReadOnlyMemory<byte> body, string? signatureHeader);

    /// <summary>
    /// The worker step: reads the event by its ID from the API (authenticated with the key, so no
    /// signature is needed), finds the subscription or the payment that it is about, and reads its
    /// current state into <see cref="StripeNotification.Subscription"/> or <see cref="StripeNotification.Purchase"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A refund or a dispute event (<c>charge.refunded</c>, <c>refund.failed</c>, <c>charge.dispute.*</c>)
    /// finds the owner of the payment: the Checkout Session of the PaymentIntent, else its invoice payment
    /// and the subscription of that invoice, else the PaymentIntent alone (a one-time payment).
    /// </para>
    /// <para>
    /// A <c>payment_intent.*</c> event of a subscription invoice gives the subscription, not a purchase.
    /// Types without a state (for example <c>checkout.session.expired</c> or a type the library does not map)
    /// give no snapshot. When the invoice lookup is not available (a non-transient error, for example a
    /// restricted key without read access to invoices), log event 4002 is written and the notification
    /// has the payment state (<see cref="StripeNotification.Purchase"/>) but no subscription snapshot. The state is always read fresh, so a repeated call gives the current state.
    /// </para>
    /// </remarks>
    /// <param name="eventId">The event ID (<see cref="StoreNotification.NotificationId"/>, <c>evt_…</c>).</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The notification with the current state, if the event has one.</returns>
    /// <exception cref="ArgumentException">The ID is not a Stripe ID.</exception>
    /// <exception cref="StoreApiException">An API call failed; retry when <see cref="StoreApiException.IsTransient"/> is <see langword="true"/>.</exception>
    /// <exception cref="SignatureVerificationException">The object mode differs from the key mode (<see cref="VerificationFailure.EnvironmentNotAccepted"/>).</exception>
    Task<StripeNotification> GetEventAsync(string eventId, CancellationToken ct = default);

    /// <summary>
    /// Recovery after missed webhooks: lists the events created at or after <paramref name="since"/>
    /// (Stripe keeps events for 30 days), newest first, 100 per request. Each notification has the IDs and
    /// the kind, as from <see cref="Parse"/>, and no state: store each <see cref="StoreNotification.NotificationId"/>
    /// in the inbox and let the worker call <see cref="GetEventAsync"/>.
    /// </summary>
    /// <param name="since">The earliest creation time (inclusive).</param>
    /// <param name="types">Up to 20 exact event types, or <see langword="null"/> for all types. Stripe takes no <c>*</c> wildcard in this filter: list each type.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The notifications.</returns>
    /// <exception cref="ArgumentException">More than 20 types, or a type that is not valid (also one with <c>*</c>).</exception>
    /// <exception cref="StoreApiException">An API call failed.</exception>
    IAsyncEnumerable<StripeNotification> ListEventsAsync(DateTimeOffset since, IReadOnlyCollection<string>? types = null, CancellationToken ct = default);
}
