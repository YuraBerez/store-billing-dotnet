using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using StoreBilling.Stripe.Logging;

namespace StoreBilling.Stripe;

/// <summary>
/// Verifies Stripe webhook events and maps the event type to a <see cref="NotificationKind"/>; reads events
/// and their current state from the API for the host worker.
/// </summary>
/// <remarks>
/// <see cref="Parse"/> makes no API call. <see cref="GetEventAsync"/> reads the event and then the state
/// through <see cref="StripeVerifier"/>, so the account token and <c>ObservedAt</c> follow the same rules
/// as a verified proof. Deduplicate on <see cref="StoreNotification.NotificationId"/>: Stripe can send an
/// event more than once.
/// </remarks>
public sealed class StripeNotificationParser : IStripeNotificationParser
{
    private readonly StripeWebhookVerifier webhookVerifier;
    private readonly StripeApiClient client;
    private readonly StripeVerifier verifier;
    private readonly ILogger logger;

    /// <summary>Creates the parser.</summary>
    /// <param name="webhookVerifier">Verifies the webhook signature.</param>
    /// <param name="client">Reads events and payments from the API.</param>
    /// <param name="verifier">Reads the current state of subscriptions and payments.</param>
    /// <param name="logger">The logger.</param>
    public StripeNotificationParser(
        StripeWebhookVerifier webhookVerifier,
        StripeApiClient client,
        StripeVerifier verifier,
        ILogger<StripeNotificationParser> logger)
    {
        ArgumentNullException.ThrowIfNull(webhookVerifier);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(logger);

        this.webhookVerifier = webhookVerifier;
        this.client = client;
        this.verifier = verifier;
        this.logger = logger;
    }

    /// <inheritdoc />
    public StripeNotification Parse(ReadOnlyMemory<byte> body, string? signatureHeader) =>
        FromEvent(webhookVerifier.Verify(body.Span, signatureHeader));

    /// <inheritdoc />
    public async Task<StripeNotification> GetEventAsync(string eventId, CancellationToken ct = default)
    {
        var stripeEvent = await client.GetEventAsync(eventId, ct).ConfigureAwait(false);
        return await ResolveAsync(stripeEvent, FromEvent(stripeEvent), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<StripeNotification> ListEventsAsync(
        DateTimeOffset since,
        IReadOnlyCollection<string>? types = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        string? startingAfter = null;
        while (true)
        {
            var page = await client.ListEventsAsync(since, types, startingAfter, ct).ConfigureAwait(false);
            var events = page.Data ?? [];
            foreach (var stripeEvent in events)
            {
                yield return FromEvent(stripeEvent);
            }

            if (page.HasMore != true || events.Count == 0)
            {
                yield break;
            }

            startingAfter = events[^1].Id;
        }
    }

    private StripeNotification FromEvent(StripeEvent stripeEvent)
    {
        var data = stripeEvent.DataObject;
        var notification = new StripeNotification
        {
            Store = Store.Stripe,
            NotificationId = stripeEvent.Id,
            Kind = data.Id is null ? NotificationKind.Unknown : StripeKinds.Of(stripeEvent),
            RawType = stripeEvent.Type,
            SentAt = stripeEvent.Created,
            Environment = stripeEvent.Livemode ? StoreEnvironment.Production : StoreEnvironment.Sandbox,
            ObjectType = data.ObjectType,
            ObjectId = data.Id,
            ApiVersion = stripeEvent.ApiVersion,
            SubscriptionId = data.ObjectType == "subscription" && data.Id is not null ? data.Id : data.SubscriptionId,
            PaymentIntentId = data.ObjectType == "payment_intent" && data.Id is not null ? data.Id : data.PaymentIntentId,
        };
        StripeLog.NotificationParsed(logger, notification.RawType, notification.Kind);
        return notification;
    }

    /// <summary>Reads the current state of the object of the event (section 4 of the Stripe plan).</summary>
    private async Task<StripeNotification> ResolveAsync(StripeEvent stripeEvent, StripeNotification notification, CancellationToken ct)
    {
        var data = stripeEvent.DataObject;
        if (data.Id is null)
        {
            return notification;
        }

        switch (stripeEvent.Type)
        {
            case "customer.subscription.created" or "customer.subscription.updated" or "customer.subscription.deleted"
                or "customer.subscription.paused" or "customer.subscription.resumed" or "customer.subscription.trial_will_end"
                or "invoice.paid" or "invoice.payment_failed" or "invoice.payment_action_required":
                // An invoice without a subscription (a one-off invoice) has no state here.
                return notification.SubscriptionId is { } subscriptionId
                    ? notification with { Subscription = await SubscriptionAsync(subscriptionId, ct).ConfigureAwait(false) }
                    : notification;

            case "checkout.session.completed" or "checkout.session.async_payment_succeeded" or "checkout.session.async_payment_failed":
                return data.Mode switch
                {
                    "subscription" when notification.SubscriptionId is { } sessionSubscriptionId =>
                        notification with { Subscription = await SubscriptionAsync(sessionSubscriptionId, ct).ConfigureAwait(false) },
                    // A session with nothing to pay has no PaymentIntent: the session is the state.
                    "payment" => notification with { Purchase = await PurchaseAsync(notification.PaymentIntentId ?? data.Id, ct).ConfigureAwait(false) },
                    _ => notification,
                };

            case "payment_intent.succeeded" or "payment_intent.payment_failed" or "payment_intent.canceled":
                // A renewal payment of a subscription is not a one-time purchase: read the subscription.
                return await SubscriptionOfPaymentAsync(data.Id, ct).ConfigureAwait(false) is { } renewedId
                    ? notification with { SubscriptionId = renewedId, Subscription = await SubscriptionAsync(renewedId, ct).ConfigureAwait(false) }
                    : notification with { Purchase = await PurchaseAsync(data.Id, ct).ConfigureAwait(false) };

            case "charge.refunded" or "refund.failed" or "charge.dispute.created" or "charge.dispute.closed":
                return notification.PaymentIntentId is { } paymentIntentId
                    ? await PaymentAsync(stripeEvent.Type, notification, paymentIntentId, ct).ConfigureAwait(false)
                    : notification;

            default:
                return notification;
        }
    }

    /// <summary>
    /// A refund or a dispute: finds the owner of the payment (the Checkout Session, else the invoice
    /// payment and its subscription, else the payment alone) and reads its state.
    /// </summary>
    private async Task<StripeNotification> PaymentAsync(string type, StripeNotification notification, string paymentIntentId, CancellationToken ct)
    {
        var subscriptionId = await SubscriptionOfPaymentAsync(paymentIntentId, ct).ConfigureAwait(false);
        if (subscriptionId is null)
        {
            return notification with { Purchase = await PurchaseAsync(paymentIntentId, ct).ConfigureAwait(false) };
        }

        var subscription = await SubscriptionAsync(subscriptionId, ct).ConfigureAwait(false);
        if (subscription.Status == SubscriptionStatus.Expired)
        {
            subscription = await EndedSubscriptionAsync(type, subscription, paymentIntentId, ct).ConfigureAwait(false);
        }

        return notification with { SubscriptionId = subscriptionId, Subscription = subscription };
    }

    /// <summary>
    /// An ended subscription whose payment was fully refunded becomes <see cref="SubscriptionStatus.Refunded"/>;
    /// one whose dispute was lost becomes <see cref="SubscriptionStatus.Revoked"/>. A live subscription is
    /// never changed: a refund of one invoice is not a cancel.
    /// </summary>
    private async Task<SubscriptionSnapshot> EndedSubscriptionAsync(
        string type,
        SubscriptionSnapshot subscription,
        string paymentIntentId,
        CancellationToken ct)
    {
        switch (type)
        {
            case "charge.refunded":
                var paymentIntent = await client.GetPaymentIntentAsync(paymentIntentId, ct).ConfigureAwait(false);
                return StripeMapper.ToPurchase(paymentIntent, null, null, null).State == PurchaseState.Refunded
                    ? subscription with { Status = SubscriptionStatus.Refunded, RevocationReason = RevocationReason.Other }
                    : subscription;
            case "charge.dispute.closed":
                var disputes = await client.ListDisputesAsync(paymentIntentId, ct).ConfigureAwait(false);
                return disputes.Any(d => d.Status == "lost")
                    ? subscription with { Status = SubscriptionStatus.Revoked, RevocationReason = RevocationReason.Unknown }
                    : subscription;
            default:
                return subscription;
        }
    }

    /// <summary>
    /// The subscription that a payment belongs to: from its Checkout Session, else from its invoice
    /// payment. <see langword="null"/> for a one-time payment, and also when the invoice lookup is not
    /// available (a non-transient error; log event 4002): the payment state is then still read, so a
    /// refund of a one-time payment still ends access, but no subscription snapshot is guessed.
    /// </summary>
    private async Task<string?> SubscriptionOfPaymentAsync(string paymentIntentId, CancellationToken ct)
    {
        var session = await client.FindCheckoutSessionAsync(paymentIntentId, ct).ConfigureAwait(false);
        if (session is not null)
        {
            return session.Mode == "subscription" ? session.Subscription : null;
        }

        try
        {
            var invoicePayment = await client.FindInvoicePaymentAsync(paymentIntentId, ct).ConfigureAwait(false);
            return invoicePayment?.Invoice?.Parent?.SubscriptionDetails?.Subscription;
        }
        catch (StoreApiException e) when (!e.IsTransient)
        {
            StripeLog.StateUnavailable(logger, "invoice payment lookup failed" + (e.StatusCode is { } status
                ? " with HTTP " + status.ToString(CultureInfo.InvariantCulture)
                : ""));
            return null;
        }
    }

    private Task<SubscriptionSnapshot> SubscriptionAsync(string subscriptionId, CancellationToken ct) =>
        verifier.VerifySubscriptionAsync(new PurchaseProof(Store.Stripe, "", subscriptionId), ct);

    private Task<PurchaseSnapshot> PurchaseAsync(string paymentIdOrSessionId, CancellationToken ct) =>
        verifier.VerifyPurchaseAsync(new PurchaseProof(Store.Stripe, "", paymentIdOrSessionId), ct);
}
