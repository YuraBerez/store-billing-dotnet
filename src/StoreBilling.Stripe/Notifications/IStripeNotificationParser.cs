namespace StoreBilling.Stripe;

/// <summary>Verifies and parses Stripe webhook events.</summary>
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
}
