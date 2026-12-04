namespace StoreBilling.Stripe;

/// <summary>
/// A verified Stripe event (a snapshot event of a classic webhook endpoint). It keeps only the
/// envelope and the IDs and stable keys of <c>data.object</c>, not the payload: the payload shape
/// depends on the account API version and can hold personal data.
/// </summary>
public sealed record StripeEvent
{
    /// <summary>The event ID (<c>evt_…</c>). Use it to deduplicate.</summary>
    public required string Id { get; init; }

    /// <summary>The event type, for example <c>customer.subscription.updated</c>.</summary>
    public required string Type { get; init; }

    /// <summary>When Stripe created the event (second resolution). Do not use it to order events.</summary>
    public required DateTimeOffset Created { get; init; }

    /// <summary><see langword="true"/> for a live mode event, <see langword="false"/> for a test mode (sandbox) event.</summary>
    public required bool Livemode { get; init; }

    /// <summary>The API version of the payload: the account default version when the event was created.</summary>
    public string? ApiVersion { get; init; }

    /// <summary>The IDs and stable keys of <c>data.object</c>.</summary>
    public required StripeEventObject DataObject { get; init; }

    /// <summary>The changed fields of an <c>*.updated</c> event (<c>data.previous_attributes</c>), or <see langword="null"/>.</summary>
    public StripePreviousAttributes? PreviousAttributes { get; init; }
}

/// <summary>
/// The IDs and stable keys of the object of a Stripe event. A field with another JSON type than
/// expected, or an ID that is not a valid Stripe ID, reads as <see langword="null"/>.
/// </summary>
public sealed record StripeEventObject
{
    /// <summary>
    /// The object ID, for example <c>sub_…</c>, <c>in_…</c>, <c>cs_…</c>, <c>pi_…</c>, <c>ch_…</c> or
    /// <c>dp_…</c>. <see langword="null"/> for an object without an ID, for example the invoice of
    /// <c>invoice.upcoming</c>.
    /// </summary>
    public string? Id { get; init; }

    /// <summary>The object type (<c>object</c>), for example <c>subscription</c>, <c>invoice</c> or <c>checkout.session</c>.</summary>
    public string? ObjectType { get; init; }

    /// <summary>The <c>customer</c> ID (<c>cus_…</c>), if the object has one.</summary>
    public string? CustomerId { get; init; }

    /// <summary>
    /// The <c>subscription</c> field (a Checkout Session or an invoice before API version
    /// <c>2025-03-31.basil</c>), or the invoice <c>parent.subscription_details.subscription</c>.
    /// </summary>
    public string? SubscriptionId { get; init; }

    /// <summary>The <c>payment_intent</c> field (<c>pi_…</c>) of a charge, a refund, a dispute or a Checkout Session.</summary>
    public string? PaymentIntentId { get; init; }

    /// <summary>The <c>status</c> field.</summary>
    public string? Status { get; init; }

    /// <summary>The Checkout Session <c>mode</c>: <c>payment</c>, <c>subscription</c> or <c>setup</c>.</summary>
    public string? Mode { get; init; }

    /// <summary>The Checkout Session <c>payment_status</c>: <c>paid</c>, <c>unpaid</c> or <c>no_payment_required</c>.</summary>
    public string? PaymentStatus { get; init; }

    /// <summary>The invoice <c>billing_reason</c>, for example <c>subscription_create</c> or <c>subscription_cycle</c>.</summary>
    public string? BillingReason { get; init; }

    /// <summary>The subscription <c>cancel_at_period_end</c> field.</summary>
    public bool? CancelAtPeriodEnd { get; init; }

    /// <summary>The subscription <c>cancel_at</c> field.</summary>
    public DateTimeOffset? CancelAt { get; init; }
}

/// <summary>The changed fields of a Stripe <c>*.updated</c> event.</summary>
public sealed record StripePreviousAttributes
{
    /// <summary>The names of the changed fields, in payload order.</summary>
    public required IReadOnlyList<string> Keys { get; init; }

    /// <summary>The old <c>status</c>, when it changed.</summary>
    public string? Status { get; init; }

    /// <summary>
    /// <see langword="true"/> when the price (or plan) IDs or the quantities of the subscription items
    /// changed. A change of <c>items</c> alone is not enough: since API version <c>2025-03-31.basil</c>
    /// the billing period is on the items, so <c>items</c> changes on each renewal.
    /// </summary>
    public bool PlanChanged { get; init; }
}
