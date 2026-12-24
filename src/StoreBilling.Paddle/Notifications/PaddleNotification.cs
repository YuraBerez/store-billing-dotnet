namespace StoreBilling.Paddle;

/// <summary>A verified Paddle notification.</summary>
/// <remarks>
/// <see cref="StoreNotification.NotificationId"/> is the event ID (<c>evt_…</c>): deduplicate with it. Paddle
/// does not guarantee the order of delivery; compare <see cref="StoreNotification.SentAt"/> (the time the event
/// occurred) before you apply a change, and read the current state instead of trusting the order.
/// Refund kinds: an adjustment can send <c>created</c> and <c>updated</c> events that both carry the same
/// status, under different event IDs. Make a refund idempotent with <see cref="EntityId"/> (the adjustment ID)
/// and <see cref="StoreNotification.Kind"/>, not with the event ID alone.
/// <see cref="StoreNotification.RawSubtype"/> is the adjustment <c>action</c> or the transaction <c>origin</c>.
/// <see cref="StoreNotification.Environment"/> comes from <see cref="PaddleOptions.Environment"/>: a Paddle
/// webhook has no live flag.
/// </remarks>
public sealed record PaddleNotification : StoreNotification
{
    /// <summary>The <c>status</c> of the entity (for example <c>pending_approval</c> or <c>approved</c> for an adjustment, <c>trialing</c> for a subscription).</summary>
    public string? Status { get; init; }

    /// <summary>The adjustment <c>type</c> (<c>full</c> or <c>partial</c>), or <see langword="null"/>. With <see cref="Status"/> it tells a pending or partial refund (<see cref="NotificationKind.Unknown"/>) from the rest.</summary>
    public string? AdjustmentType { get; init; }

    /// <summary>
    /// The pending scheduled change of a subscription (<c>cancel</c>, <c>pause</c> or <c>resume</c>), or
    /// <see langword="null"/>. It is a level: it repeats on every later update while the change is pending, and it
    /// is <see langword="null"/> again when the change is removed.
    /// </summary>
    public string? ScheduledChangeAction { get; init; }

    /// <summary>
    /// The current state of the subscription, from <see cref="IPaddleNotificationParser.GetEventAsync"/> and the verifier
    /// (not the state at the time of the event). <see langword="null"/> from <c>Parse</c> and for an event without a subscription.
    /// </summary>
    public SubscriptionSnapshot? Subscription { get; init; }

    /// <summary>The current state of the one-time transaction; <see langword="null"/> from <c>Parse</c> and for an event without one.</summary>
    public PurchaseSnapshot? Purchase { get; init; }

    /// <summary>The entity type: the first part of the event type, for example <c>subscription</c>, <c>transaction</c> or <c>adjustment</c>.</summary>
    public string? EntityType { get; init; }

    /// <summary>The ID of the entity in <c>data</c>, or <see langword="null"/>.</summary>
    public string? EntityId { get; init; }

    /// <summary>The subscription ID (<c>sub_…</c>): the entity itself, or the subscription of a transaction or an adjustment.</summary>
    public string? SubscriptionId { get; init; }

    /// <summary>The transaction ID (<c>txn_…</c>): the entity itself, or the transaction of an adjustment.</summary>
    public string? TransactionId { get; init; }
}
