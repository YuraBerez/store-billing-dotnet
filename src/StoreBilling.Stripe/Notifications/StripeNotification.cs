namespace StoreBilling.Stripe;

/// <summary>
/// A verified Stripe webhook event. <see cref="StoreNotification.NotificationId"/> is the event ID
/// (<c>evt_…</c>), <see cref="StoreNotification.RawType"/> the event type,
/// <see cref="StoreNotification.SentAt"/> the event <c>created</c> time and
/// <see cref="StoreNotification.Environment"/> follows <c>livemode</c>. The record keeps no payload.
/// </summary>
/// <remarks>
/// <see cref="StoreNotification.Kind"/> is a hint computed from the payload. The state is never taken
/// from the payload: Stripe does not keep the event order, and the payload uses the account API version.
/// <see cref="IStripeNotificationParser.GetEventAsync"/> reads the event by its ID and then the current
/// state from the API into <see cref="Subscription"/> or <see cref="Purchase"/>.
/// </remarks>
public sealed record StripeNotification : StoreNotification
{
    /// <summary>The type of the event object, for example <c>subscription</c>, <c>invoice</c>, <c>checkout.session</c> or <c>charge</c>.</summary>
    public string? ObjectType { get; init; }

    /// <summary>
    /// The ID of the event object, or <see langword="null"/> when the object has none (for example
    /// <c>invoice.upcoming</c>). Such an event has the kind <see cref="NotificationKind.Unknown"/>;
    /// answer it with 2xx.
    /// </summary>
    public string? ObjectId { get; init; }

    /// <summary>The API version of the event payload.</summary>
    public string? ApiVersion { get; init; }

    /// <summary>
    /// The subscription (<c>sub_…</c>) that the event is about: from the payload, or found by
    /// <see cref="IStripeNotificationParser.GetEventAsync"/> for a refund or a dispute of a subscription payment.
    /// </summary>
    public string? SubscriptionId { get; init; }

    /// <summary>The PaymentIntent (<c>pi_…</c>) that the event is about, when the payload names it.</summary>
    public string? PaymentIntentId { get; init; }

    /// <summary>
    /// The current state of the subscription, read by <see cref="IStripeNotificationParser.GetEventAsync"/>;
    /// always <see langword="null"/> after <see cref="IStripeNotificationParser.Parse"/>.
    /// </summary>
    /// <remarks>
    /// A refund or a lost dispute of one subscription payment does not end a live subscription: the status
    /// stays as Stripe reports it. Only when the subscription has ended (Stripe <c>canceled</c> or
    /// <c>incomplete_expired</c>) does a full refund give <see cref="SubscriptionStatus.Refunded"/>
    /// (<see cref="RevocationReason.Other"/>) and a lost dispute <see cref="SubscriptionStatus.Revoked"/>
    /// (<see cref="RevocationReason.Unknown"/>). To end access at once, cancel the subscription in Stripe.
    /// </remarks>
    public SubscriptionSnapshot? Subscription { get; init; }

    /// <summary>
    /// The current state of the one-time payment, read by <see cref="IStripeNotificationParser.GetEventAsync"/>;
    /// always <see langword="null"/> after <see cref="IStripeNotificationParser.Parse"/>. A full refund or a
    /// lost dispute gives <see cref="PurchaseState.Refunded"/>.
    /// </summary>
    public PurchaseSnapshot? Purchase { get; init; }
}
