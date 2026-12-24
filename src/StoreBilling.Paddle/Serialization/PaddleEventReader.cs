using System.Text.Json;

namespace StoreBilling.Paddle.Serialization;

/// <summary>Builds a <see cref="PaddleEvent"/> from a raw envelope: the same rules for a webhook and for an event read from the API.</summary>
internal static class PaddleEventReader
{
    public static PaddleEvent? Read(PaddleEventEnvelope? envelope)
    {
        if (envelope is not { OccurredAt: { } occurredAt, Data: { ValueKind: JsonValueKind.Object } data }
            || !PaddleIds.IsValid(envelope.EventId)
            || string.IsNullOrEmpty(envelope.EventType))
        {
            return null;
        }

        return new PaddleEvent
        {
            EventId = envelope.EventId!,
            EventType = envelope.EventType,
            OccurredAt = occurredAt,
            NotificationId = PaddleIds.IsValid(envelope.NotificationId) ? envelope.NotificationId : null,
            Data = ReadData(data),
        };
    }

    // The event is signed and the envelope is valid: the shape of data never fails it.
    private static PaddleEventData ReadData(JsonElement data)
    {
        string? scheduled = null;
        if (data.TryGetProperty("scheduled_change", out var change) && change.ValueKind == JsonValueKind.Object)
        {
            scheduled = String(change, "action");
        }

        return new PaddleEventData
        {
            Id = Id(data, "id"),
            Status = String(data, "status"),
            Origin = String(data, "origin"),
            Action = String(data, "action"),
            AdjustmentType = String(data, "type"),
            ScheduledChangeAction = scheduled,
            HasTrial = HasTrial(data),
            SubscriptionId = Id(data, "subscription_id"),
            TransactionId = Id(data, "transaction_id"),
        };
    }

    private static bool HasTrial(JsonElement data)
    {
        if (data.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
            && items.EnumerateArray().Any(i => i.ValueKind == JsonValueKind.Object
                && i.TryGetProperty("trial_dates", out var dates) && dates.ValueKind == JsonValueKind.Object))
        {
            return true;
        }

        // started_at is the start of the trial; first_billed_at is the first charge (documented to differ after a trial).
        return Time(data, "started_at") is { } started && Time(data, "first_billed_at") is { } billed
            && billed - started >= TimeSpan.FromHours(1);
    }

    private static DateTimeOffset? Time(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        && value.TryGetDateTimeOffset(out var time) ? time : null;

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Id(JsonElement element, string name) =>
        String(element, name) is { } id && PaddleIds.IsValid(id) ? id : null;
}
