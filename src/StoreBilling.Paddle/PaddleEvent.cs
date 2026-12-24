namespace StoreBilling.Paddle;

/// <summary>
/// A verified Paddle notification envelope. It keeps the envelope and the ID of <c>data</c>, not the
/// payload: the payload shape depends on the API version of the notification destination and can hold
/// personal data.
/// </summary>
public sealed record PaddleEvent
{
    /// <summary>The event ID (<c>evt_…</c>). Use it to deduplicate.</summary>
    public required string EventId { get; init; }

    /// <summary>The event type, for example <c>subscription.activated</c> or <c>transaction.completed</c>.</summary>
    public required string EventType { get; init; }

    /// <summary>When the event happened. Paddle does not guarantee the order of delivery: compare this value before you apply a change.</summary>
    public required DateTimeOffset OccurredAt { get; init; }

    /// <summary>The notification ID (<c>ntf_…</c>) of this delivery, or <see langword="null"/> when the payload has none.</summary>
    public string? NotificationId { get; init; }

    /// <summary>The ID of the entity in <c>data</c> (for example <c>sub_…</c>, <c>txn_…</c> or <c>adj_…</c>), or <see langword="null"/>.</summary>
    public string? DataId { get; init; }
}
