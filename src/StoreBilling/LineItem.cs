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
}
