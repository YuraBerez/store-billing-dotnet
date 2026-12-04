using System.Text.Json.Serialization;

namespace StoreBilling.Stripe.Serialization;

/// <summary>Source-generated System.Text.Json metadata for the Stripe payloads (snake_case field names).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(StripeEventEnvelope))]
[JsonSerializable(typeof(StripeSubscription))]
[JsonSerializable(typeof(StripeInvoice))]
[JsonSerializable(typeof(StripeCheckoutSession))]
[JsonSerializable(typeof(StripePaymentIntent))]
[JsonSerializable(typeof(StripeCharge))]
[JsonSerializable(typeof(StripeList<StripeSubscription>))]
[JsonSerializable(typeof(StripeList<StripeCheckoutSession>))]
[JsonSerializable(typeof(StripeList<StripeDispute>))]
[JsonSerializable(typeof(StripeList<StripeLineItem>))]
[JsonSerializable(typeof(StripeList<StripeSubscriptionItem>))]
[JsonSerializable(typeof(StripeList<StripeInvoicePayment>))]
[JsonSerializable(typeof(StripeList<StripeEventEnvelope>))]
[JsonSerializable(typeof(StripeErrorResponse))]
internal sealed partial class StripeJsonContext : JsonSerializerContext;
