using System.Text.Json.Serialization;

namespace StoreBilling.Stripe.Serialization;

/// <summary>Source-generated System.Text.Json metadata for the Stripe payloads (snake_case field names).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(StripeEventEnvelope))]
internal sealed partial class StripeJsonContext : JsonSerializerContext;
