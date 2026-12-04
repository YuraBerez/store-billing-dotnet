using System.Text.Json;

namespace StoreBilling.Stripe.Serialization;

/// <summary>The raw event envelope. <c>data</c> stays a <see cref="JsonElement"/>, so a field of another type does not fail the event.</summary>
internal sealed record StripeEventEnvelope
{
    public string? Id { get; init; }

    public string? Type { get; init; }

    public long? Created { get; init; }

    public bool? Livemode { get; init; }

    public string? ApiVersion { get; init; }

    public string? Account { get; init; }

    public StripeEventData? Data { get; init; }
}

/// <summary>The raw <c>data</c> block of an event.</summary>
internal sealed record StripeEventData
{
    public JsonElement? Object { get; init; }

    public JsonElement? PreviousAttributes { get; init; }
}
