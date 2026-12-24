using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoreBilling.Paddle.Serialization;

/// <summary>The raw notification envelope. <c>data</c> stays a <see cref="JsonElement"/>, so a field of another type does not fail the event.</summary>
internal sealed record PaddleEventEnvelope
{
    public string? EventId { get; init; }

    public string? EventType { get; init; }

    public DateTimeOffset? OccurredAt { get; init; }

    public string? NotificationId { get; init; }

    public JsonElement? Data { get; init; }
}

/// <summary>Source-generated System.Text.Json metadata for the Paddle payloads (snake_case field names).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(PaddleEventEnvelope))]
internal sealed partial class PaddleJsonContext : JsonSerializerContext;
