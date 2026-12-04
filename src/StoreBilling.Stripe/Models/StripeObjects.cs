using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using StoreBilling.Stripe.Serialization;

namespace StoreBilling.Stripe;

// Raw Stripe API objects: only the fields that the library reads, in the shape of the pinned API
// version (StripeApiVersion.Default). Unknown fields are ignored; a missing field reads as null.
// Times are Unix seconds, amounts are in the minor unit of the currency.

/// <summary>A page of a Stripe list (<c>object = list</c>).</summary>
/// <typeparam name="T">The item type.</typeparam>
public sealed record StripeList<T>
{
    /// <summary>The items of the page.</summary>
    public IReadOnlyList<T>? Data { get; init; }

    /// <summary><see langword="true"/> when more items follow; pass the ID of the last item as <c>starting_after</c>.</summary>
    public bool? HasMore { get; init; }
}

/// <summary>A Stripe subscription (<c>sub_…</c>).</summary>
public sealed record StripeSubscription
{
    /// <summary>The subscription ID (<c>sub_…</c>).</summary>
    public string? Id { get; init; }

    /// <summary>
    /// <c>incomplete</c>, <c>incomplete_expired</c>, <c>trialing</c>, <c>active</c>, <c>past_due</c>,
    /// <c>canceled</c>, <c>unpaid</c> or <c>paused</c>.
    /// </summary>
    public string? Status { get; init; }

    /// <summary>The customer ID (<c>cus_…</c>).</summary>
    [JsonConverter(typeof(StripeIdConverter))]
    public string? Customer { get; init; }

    /// <summary>The subscription items. Each has its own price and, since API version <c>2025-03-31.basil</c>, its own period.</summary>
    public StripeList<StripeSubscriptionItem>? Items { get; init; }

    /// <summary><c>charge_automatically</c> or <c>send_invoice</c>.</summary>
    public string? CollectionMethod { get; init; }

    /// <summary><see langword="true"/> when the subscription ends at the end of the current period.</summary>
    public bool? CancelAtPeriodEnd { get; init; }

    /// <summary>The time when the subscription is set to end, if any.</summary>
    public long? CancelAt { get; init; }

    /// <summary>The time when the subscription was canceled, if any.</summary>
    public long? CanceledAt { get; init; }

    /// <summary>The time when the subscription ended, if it ended.</summary>
    public long? EndedAt { get; init; }

    /// <summary>The start time of the subscription.</summary>
    public long? StartDate { get; init; }

    /// <summary>The end of the trial, if the subscription has a trial.</summary>
    public long? TrialEnd { get; init; }

    /// <summary>The latest invoice: the full object when expanded, else only its ID.</summary>
    [JsonConverter(typeof(StripeInvoiceConverter))]
    public StripeInvoice? LatestInvoice { get; init; }

    /// <summary>The discounts of the subscription (IDs, or objects when expanded).</summary>
    public IReadOnlyList<JsonElement>? Discounts { get; init; }

    /// <summary>The metadata that the merchant set. It can hold personal data; never log it.</summary>
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }

    /// <summary><see langword="true"/> for a live mode object.</summary>
    public bool? Livemode { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id).Append(", Status = ").Append(Status).Append(", Livemode = ").Append(Livemode);
        return true;
    }
}

/// <summary>A subscription item (<c>si_…</c>).</summary>
public sealed record StripeSubscriptionItem
{
    /// <summary>The item ID (<c>si_…</c>).</summary>
    public string? Id { get; init; }

    /// <summary>The price of the item.</summary>
    public StripePrice? Price { get; init; }

    /// <summary>The quantity.</summary>
    public long? Quantity { get; init; }

    /// <summary>The start of the current period of the item.</summary>
    public long? CurrentPeriodStart { get; init; }

    /// <summary>The end of the current period of the item.</summary>
    public long? CurrentPeriodEnd { get; init; }
}

/// <summary>A Stripe price (<c>price_…</c>).</summary>
public sealed record StripePrice
{
    /// <summary>The price ID (<c>price_…</c>).</summary>
    public string? Id { get; init; }

    /// <summary>The product ID (<c>prod_…</c>).</summary>
    [JsonConverter(typeof(StripeIdConverter))]
    public string? Product { get; init; }

    /// <summary>The unit amount in the minor unit of the currency, or <see langword="null"/> (for example a usage-based price).</summary>
    public long? UnitAmount { get; init; }

    /// <summary>The lowercase ISO currency code, for example <c>usd</c>.</summary>
    public string? Currency { get; init; }
}

/// <summary>A Stripe invoice (<c>in_…</c>), with the fields that the subscription mapping reads.</summary>
public sealed record StripeInvoice
{
    /// <summary>The invoice ID (<c>in_…</c>).</summary>
    public string? Id { get; init; }

    /// <summary><c>draft</c>, <c>open</c>, <c>paid</c>, <c>uncollectible</c> or <c>void</c>.</summary>
    public string? Status { get; init; }

    /// <summary>The time of the next automatic payment attempt. <see langword="null"/> when no retry is planned, and always for <c>send_invoice</c>.</summary>
    public long? NextPaymentAttempt { get; init; }

    /// <summary><c>charge_automatically</c> or <c>send_invoice</c>.</summary>
    public string? CollectionMethod { get; init; }

    /// <summary>What created the invoice. For a subscription invoice, <see cref="StripeInvoiceParent.SubscriptionDetails"/> names the subscription.</summary>
    public StripeInvoiceParent? Parent { get; init; }
}

/// <summary>The <c>parent</c> of an invoice (API version <c>2025-03-31.basil</c> and later).</summary>
public sealed record StripeInvoiceParent
{
    /// <summary><c>subscription_details</c> or <c>quote_details</c>.</summary>
    public string? Type { get; init; }

    /// <summary>The subscription details, when a subscription created the invoice.</summary>
    public StripeInvoiceSubscriptionDetails? SubscriptionDetails { get; init; }
}

/// <summary>The <c>parent.subscription_details</c> of an invoice.</summary>
public sealed record StripeInvoiceSubscriptionDetails
{
    /// <summary>The subscription that created the invoice (<c>sub_…</c>).</summary>
    [JsonConverter(typeof(StripeIdConverter))]
    public string? Subscription { get; init; }
}

/// <summary>
/// A payment of an invoice (<c>inpay_…</c>). Since API version <c>2025-03-31.basil</c> a charge and a
/// PaymentIntent have no <c>invoice</c> field; this object links a payment to its invoice.
/// </summary>
public sealed record StripeInvoicePayment
{
    /// <summary>The invoice payment ID.</summary>
    public string? Id { get; init; }

    /// <summary>The invoice that was paid: the full object when expanded, else only its ID.</summary>
    [JsonConverter(typeof(StripeInvoiceConverter))]
    public StripeInvoice? Invoice { get; init; }

    /// <summary><c>open</c>, <c>paid</c> or <c>canceled</c>.</summary>
    public string? Status { get; init; }
}

/// <summary>A Stripe Checkout Session (<c>cs_test_…</c> or <c>cs_live_…</c>).</summary>
public sealed record StripeCheckoutSession
{
    /// <summary>The session ID.</summary>
    public string? Id { get; init; }

    /// <summary><c>payment</c>, <c>subscription</c> or <c>setup</c>.</summary>
    public string? Mode { get; init; }

    /// <summary><c>open</c>, <c>complete</c> or <c>expired</c>.</summary>
    public string? Status { get; init; }

    /// <summary><c>paid</c>, <c>unpaid</c> or <c>no_payment_required</c>.</summary>
    public string? PaymentStatus { get; init; }

    /// <summary>The reference that the merchant (or a Payment Link URL) set. It can identify a user; never log it.</summary>
    public string? ClientReferenceId { get; init; }

    /// <summary>The PaymentIntent of a <c>payment</c> session (<c>pi_…</c>).</summary>
    [JsonConverter(typeof(StripeIdConverter))]
    public string? PaymentIntent { get; init; }

    /// <summary>The subscription of a <c>subscription</c> session (<c>sub_…</c>).</summary>
    [JsonConverter(typeof(StripeIdConverter))]
    public string? Subscription { get; init; }

    /// <summary>The line items, when the request included them (<c>expand[]=line_items</c>).</summary>
    public StripeList<StripeLineItem>? LineItems { get; init; }

    /// <summary>The metadata of the session. It can hold personal data; never log it.</summary>
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }

    /// <summary><see langword="true"/> for a live mode object.</summary>
    public bool? Livemode { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id).Append(", Mode = ").Append(Mode).Append(", Status = ").Append(Status)
            .Append(", ClientReferenceId = ").Append(ClientReferenceId is null ? "null" : "***");
        return true;
    }
}

/// <summary>A line item of a Checkout Session.</summary>
public sealed record StripeLineItem
{
    /// <summary>The line item ID (<c>li_…</c>).</summary>
    public string? Id { get; init; }

    /// <summary>The price.</summary>
    public StripePrice? Price { get; init; }

    /// <summary>The quantity.</summary>
    public long? Quantity { get; init; }
}

/// <summary>A Stripe PaymentIntent (<c>pi_…</c>).</summary>
public sealed record StripePaymentIntent
{
    /// <summary>The PaymentIntent ID (<c>pi_…</c>).</summary>
    public string? Id { get; init; }

    /// <summary>
    /// <c>requires_payment_method</c>, <c>requires_confirmation</c>, <c>requires_action</c>,
    /// <c>processing</c>, <c>requires_capture</c>, <c>canceled</c> or <c>succeeded</c>.
    /// </summary>
    public string? Status { get; init; }

    /// <summary>The amount in the minor unit of the currency.</summary>
    public long? Amount { get; init; }

    /// <summary>The lowercase ISO currency code.</summary>
    public string? Currency { get; init; }

    /// <summary>The latest charge: the full object when expanded, else only its ID.</summary>
    [JsonConverter(typeof(StripeChargeConverter))]
    public StripeCharge? LatestCharge { get; init; }

    /// <summary>The metadata that the merchant set. It can hold personal data; never log it.</summary>
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }

    /// <summary><see langword="true"/> for a live mode object.</summary>
    public bool? Livemode { get; init; }

    /// <summary>The creation time.</summary>
    public long? Created { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id).Append(", Status = ").Append(Status).Append(", Livemode = ").Append(Livemode);
        return true;
    }
}

/// <summary>A Stripe charge (<c>ch_…</c> or <c>py_…</c>).</summary>
public sealed record StripeCharge
{
    /// <summary>The charge ID.</summary>
    public string? Id { get; init; }

    /// <summary>The amount in the minor unit of the currency.</summary>
    public long? Amount { get; init; }

    /// <summary>The refunded amount in the minor unit of the currency.</summary>
    public long? AmountRefunded { get; init; }

    /// <summary><see langword="true"/> when the charge is fully refunded. It stays <see langword="false"/> after a partial refund.</summary>
    public bool? Refunded { get; init; }

    /// <summary><see langword="true"/> when the charge has a dispute.</summary>
    public bool? Disputed { get; init; }

    /// <summary>The PaymentIntent of the charge (<c>pi_…</c>).</summary>
    [JsonConverter(typeof(StripeIdConverter))]
    public string? PaymentIntent { get; init; }

    /// <summary>The creation time.</summary>
    public long? Created { get; init; }
}

/// <summary>A Stripe dispute (<c>dp_…</c> or <c>du_…</c>).</summary>
public sealed record StripeDispute
{
    /// <summary>The dispute ID.</summary>
    public string? Id { get; init; }

    /// <summary>
    /// For example <c>needs_response</c>, <c>under_review</c>, <c>won</c>, <c>lost</c>,
    /// <c>warning_closed</c> or <c>prevented</c>.
    /// </summary>
    public string? Status { get; init; }

    /// <summary>The PaymentIntent of the disputed charge (<c>pi_…</c>).</summary>
    [JsonConverter(typeof(StripeIdConverter))]
    public string? PaymentIntent { get; init; }
}

/// <summary>The body of a Stripe error response.</summary>
internal sealed record StripeErrorResponse
{
    public StripeError? Error { get; init; }
}

/// <summary>A Stripe error object. Only the type and the code are read; the message can hold request values.</summary>
internal sealed record StripeError
{
    public string? Type { get; init; }

    public string? Code { get; init; }
}
