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
/// Read the current state of <see cref="SubscriptionId"/> or <see cref="PaymentIntentId"/> from the API.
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

    /// <summary>The subscription (<c>sub_…</c>) that the event is about, when the payload names it.</summary>
    public string? SubscriptionId { get; init; }

    /// <summary>The PaymentIntent (<c>pi_…</c>) that the event is about, when the payload names it.</summary>
    public string? PaymentIntentId { get; init; }
}
