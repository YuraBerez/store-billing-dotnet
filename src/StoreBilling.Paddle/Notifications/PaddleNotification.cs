namespace StoreBilling.Paddle;

/// <summary>A verified Paddle notification.</summary>
/// <remarks>
/// <see cref="StoreNotification.NotificationId"/> is the event ID (<c>evt_…</c>): deduplicate with it. Paddle
/// does not guarantee the order of delivery; compare <see cref="StoreNotification.SentAt"/> (the time the event
/// occurred) before you apply a change, and read the current state instead of trusting the order.
/// <see cref="StoreNotification.RawSubtype"/> is the adjustment <c>action</c> or the transaction <c>origin</c>.
/// <see cref="StoreNotification.Environment"/> comes from <see cref="PaddleOptions.Environment"/>: a Paddle
/// webhook has no live flag.
/// </remarks>
public sealed record PaddleNotification : StoreNotification
{
    /// <summary>The entity type: the first part of the event type, for example <c>subscription</c>, <c>transaction</c> or <c>adjustment</c>.</summary>
    public string? EntityType { get; init; }

    /// <summary>The ID of the entity in <c>data</c>, or <see langword="null"/>.</summary>
    public string? EntityId { get; init; }

    /// <summary>The subscription ID (<c>sub_…</c>): the entity itself, or the subscription of a transaction or an adjustment.</summary>
    public string? SubscriptionId { get; init; }

    /// <summary>The transaction ID (<c>txn_…</c>): the entity itself, or the transaction of an adjustment.</summary>
    public string? TransactionId { get; init; }
}
