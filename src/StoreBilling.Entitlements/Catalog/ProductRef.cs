namespace StoreBilling.Entitlements;

/// <summary>
/// A store product as the catalog sees it. A <see langword="null"/> <see cref="PlanId"/> or
/// <see cref="OfferId"/> matches any value. All values are compared ordinal.
/// </summary>
public sealed record ProductRef
{
    /// <summary>The store that sells the product.</summary>
    public required Store Store { get; init; }

    /// <summary>The store product identifier.</summary>
    public required string ProductId { get; init; }

    /// <summary>
    /// The plan: a Google Play base plan of a subscription or purchase option of a one-time product.
    /// <see langword="null"/> matches every plan of the product. The App Store has no plans.
    /// </summary>
    public string? PlanId { get; init; }

    /// <summary>The offer: a Google Play offer ID or an App Store offer identifier. <see langword="null"/> matches every offer.</summary>
    public string? OfferId { get; init; }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="item"/> has this product and, if they are
    /// set, this plan and this offer. The store is not compared: a line item has no store.
    /// </summary>
    /// <param name="item">A line item of a store grant or a snapshot.</param>
    public bool Matches(LineItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return string.Equals(ProductId, item.ProductId, StringComparison.Ordinal)
            && (PlanId is null || string.Equals(PlanId, item.PlanId, StringComparison.Ordinal))
            && (OfferId is null || string.Equals(OfferId, item.OfferId, StringComparison.Ordinal));
    }
}
