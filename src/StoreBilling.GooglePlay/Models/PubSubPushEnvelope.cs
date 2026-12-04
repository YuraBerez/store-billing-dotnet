using System.Text.Json.Serialization;

namespace StoreBilling.GooglePlay.Models;

/// <summary>The body of a Pub/Sub push request (wrapped format).</summary>
internal sealed record PubSubPushEnvelope
{
    public PubSubMessage? Message { get; init; }

    public string? Subscription { get; init; }
}

/// <summary>A Pub/Sub message. Pub/Sub sends the IDs and times in camelCase and in snake_case.</summary>
internal sealed record PubSubMessage
{
    public string? Data { get; init; }

    public string? MessageId { get; init; }

    [JsonPropertyName("message_id")]
    public string? MessageIdSnakeCase { get; init; }

    public string? PublishTime { get; init; }

    [JsonPropertyName("publish_time")]
    public string? PublishTimeSnakeCase { get; init; }
}
