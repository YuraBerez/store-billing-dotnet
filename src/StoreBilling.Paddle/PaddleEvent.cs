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

    /// <summary>The stable keys of <c>data</c>.</summary>
    public required PaddleEventData Data { get; init; }
}

/// <summary>
/// The IDs and stable keys of the <c>data</c> entity of a Paddle event. A field with another JSON type
/// than expected, or an ID that is not a valid Paddle ID, reads as <see langword="null"/>.
/// </summary>
public sealed record PaddleEventData
{
    /// <summary>The entity ID (for example <c>sub_…</c>, <c>txn_…</c> or <c>adj_…</c>), or <see langword="null"/>.</summary>
    public string? Id { get; init; }

    /// <summary>The <c>status</c> field.</summary>
    public string? Status { get; init; }

    /// <summary>The transaction <c>origin</c>, for example <c>web</c>, <c>subscription_recurring</c> or <c>subscription_charge</c>.</summary>
    public string? Origin { get; init; }

    /// <summary>The adjustment <c>action</c>, for example <c>refund</c>, <c>chargeback</c> or <c>chargeback_warning</c>.</summary>
    public string? Action { get; init; }

    /// <summary>The adjustment <c>type</c>: <c>full</c> or <c>partial</c>.</summary>
    public string? AdjustmentType { get; init; }

    /// <summary>The <c>action</c> of the <c>scheduled_change</c> of a subscription (<c>cancel</c>, <c>pause</c> or <c>resume</c>), or <see langword="null"/> when none is scheduled.</summary>
    public string? ScheduledChangeAction { get; init; }

    /// <summary>
    /// <see langword="true"/> when the subscription had a trial: an item has <c>trial_dates</c>, or
    /// <c>first_billed_at</c> is at least one hour after <c>started_at</c>. Best effort from the payload.
    /// </summary>
    public bool HasTrial { get; init; }

    /// <summary>The <c>subscription_id</c> field (<c>sub_…</c>) of a transaction or an adjustment.</summary>
    public string? SubscriptionId { get; init; }

    /// <summary>The <c>transaction_id</c> field (<c>txn_…</c>) of an adjustment.</summary>
    public string? TransactionId { get; init; }
}
