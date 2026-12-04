namespace StoreBilling;

/// <summary>One product in a purchase.</summary>
public sealed record LineItem
{
    /// <summary>The store product identifier.</summary>
    public required string ProductId { get; init; }

    /// <summary>The quantity.</summary>
    public int Quantity { get; init; } = 1;

    /// <summary>The purchase option identifier, if the store has one.</summary>
    public string? PurchaseOptionId { get; init; }

    /// <summary>The offer identifier, if the store has one.</summary>
    public string? OfferId { get; init; }

    /// <summary>
    /// The plan of the item, if the store has one. Google Play: the base plan ID of a subscription
    /// item, or the purchase option ID of a one-time item (the same value as
    /// <see cref="PurchaseOptionId"/>). App Store: <see langword="null"/>.
    /// </summary>
    public string? PlanId { get; init; }

    /// <summary>
    /// The end of the paid period of this item, if the store gives one per item. Google Play: the
    /// expiry time of the subscription line item. App Store and one-time purchases: <see langword="null"/>.
    /// </summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}
