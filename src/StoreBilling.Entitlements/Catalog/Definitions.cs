namespace StoreBilling.Entitlements;

/// <summary>A feature that the host checks, for example <c>offline_maps</c>.</summary>
/// <param name="Key">The feature key (<c>^[a-z0-9][a-z0-9._-]{0,63}$</c>).</param>
public sealed record FeatureDefinition(string Key)
{
    /// <summary>A name for an admin UI.</summary>
    public string? DisplayName { get; init; }
}

/// <summary>A named set of features, for example <c>premium</c>.</summary>
/// <param name="Key">The entitlement key (<c>^[a-z0-9][a-z0-9._-]{0,63}$</c>).</param>
public sealed record EntitlementDefinition(string Key)
{
    /// <summary>A name for an admin UI.</summary>
    public string? DisplayName { get; init; }

    /// <summary>The keys of the features that the entitlement gives.</summary>
    public IReadOnlyList<string> FeatureKeys { get; init; } = [];
}

/// <summary>A known store product and the entitlements it gives.</summary>
/// <param name="Product">The store product.</param>
public sealed record ProductMapping(ProductRef Product)
{
    /// <summary>A name for an admin UI.</summary>
    public string? DisplayName { get; init; }

    /// <summary>The entitlement keys that the product gives. Empty: the product is known but gives nothing.</summary>
    public IReadOnlyList<string> EntitlementKeys { get; init; } = [];
}
