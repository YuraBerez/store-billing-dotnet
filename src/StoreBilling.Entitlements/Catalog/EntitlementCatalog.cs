using System.Collections.Frozen;

namespace StoreBilling.Entitlements;

/// <summary>
/// An immutable, validated catalog of features, entitlements and store products. A store that
/// saves the catalog gives it a new <see cref="Version"/> on every save (optimistic concurrency).
/// </summary>
public sealed class EntitlementCatalog
{
    private const int MaxVersionLength = 64;

    private readonly Dictionary<(Store Store, string ProductId), ProductMapping[]> productLookup;
    private readonly Dictionary<string, EntitlementDefinition> entitlementsByKey;

    private EntitlementCatalog(
        string version,
        FeatureDefinition[] features,
        EntitlementDefinition[] entitlements,
        ProductMapping[] products)
    {
        Version = version;
        Features = features;
        Entitlements = entitlements;
        Products = products;
        entitlementsByKey = entitlements.ToDictionary(e => e.Key, StringComparer.Ordinal);
        productLookup = products
            .GroupBy(p => (p.Product.Store, p.Product.ProductId))
            .ToDictionary(g => g.Key, g => g.ToArray());
    }

    /// <summary>A catalog without definitions. Its version is <c>empty</c>.</summary>
    public static EntitlementCatalog Empty { get; } = new("empty", [], [], []);

    /// <summary>The version of the catalog. It changes on every save.</summary>
    public string Version { get; }

    /// <summary>The features.</summary>
    public IReadOnlyList<FeatureDefinition> Features { get; }

    /// <summary>The entitlements.</summary>
    public IReadOnlyList<EntitlementDefinition> Entitlements { get; }

    /// <summary>The known store products.</summary>
    public IReadOnlyList<ProductMapping> Products { get; }

    /// <summary>Validates the definitions and creates a catalog. The lists are copied.</summary>
    /// <param name="features">The features.</param>
    /// <param name="entitlements">The entitlements. Each feature key must be in <paramref name="features"/>.</param>
    /// <param name="products">The products. Each entitlement key must be in <paramref name="entitlements"/>.</param>
    /// <param name="version">The version, at most 64 characters; <see langword="null"/> makes a new one.</param>
    /// <returns>The catalog.</returns>
    /// <exception cref="StoreConfigurationException">
    /// A key does not have the format <c>^[a-z0-9][a-z0-9._-]{0,63}$</c>, a key or a product is
    /// there twice, a reference names an unknown feature or entitlement, a product ID is empty, or
    /// a plan or offer ID is empty instead of <see langword="null"/>.
    /// </exception>
    public static EntitlementCatalog Create(
        IEnumerable<FeatureDefinition> features,
        IEnumerable<EntitlementDefinition> entitlements,
        IEnumerable<ProductMapping> products,
        string? version = null)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(entitlements);
        ArgumentNullException.ThrowIfNull(products);

        if (version is not null && (string.IsNullOrWhiteSpace(version) || version.Length > MaxVersionLength))
        {
            throw new StoreConfigurationException($"The catalog version must not be empty and must have at most {MaxVersionLength} characters.");
        }

        var featureList = features.Select(f => f ?? throw Invalid("A feature is null.")).ToArray();
        var featureKeys = UniqueKeys(featureList.Select(f => f.Key), "feature");

        var entitlementList = entitlements
            .Select(e => e ?? throw Invalid("An entitlement is null."))
            .Select(e => e with { FeatureKeys = [.. e.FeatureKeys ?? []] })
            .ToArray();
        var entitlementKeys = UniqueKeys(entitlementList.Select(e => e.Key), "entitlement");
        foreach (var entitlement in entitlementList)
        {
            CheckReferences(entitlement.FeatureKeys, featureKeys, "feature", $"entitlement '{entitlement.Key}'");
        }

        var productList = products
            .Select(p => p?.Product is null ? throw Invalid("A product mapping or its product is null.") : p)
            .Select(p => p with { EntitlementKeys = [.. p.EntitlementKeys ?? []] })
            .ToArray();
        var seen = new HashSet<ProductRef>();
        foreach (var mapping in productList)
        {
            var product = mapping.Product;
            if (string.IsNullOrWhiteSpace(product.ProductId))
            {
                throw Invalid("A product ID is empty.");
            }

            if (product.PlanId is { Length: 0 } || product.OfferId is { Length: 0 })
            {
                throw Invalid($"Product '{product.ProductId}' has an empty plan or offer ID; use null to match any value.");
            }

            if (!seen.Add(product))
            {
                throw Invalid($"Product '{product.ProductId}' ({product.Store}, plan '{product.PlanId}', offer '{product.OfferId}') is mapped twice.");
            }

            CheckReferences(mapping.EntitlementKeys, entitlementKeys, "entitlement", $"product '{product.ProductId}'");
        }

        return new EntitlementCatalog(version ?? Guid.NewGuid().ToString("N"), featureList, entitlementList, productList);
    }

    /// <summary>Returns the union of the entitlement keys of every product mapping that matches the item.</summary>
    /// <param name="store">The store of the item.</param>
    /// <param name="item">The line item.</param>
    public IReadOnlySet<string> ResolveEntitlements(Store store, LineItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!productLookup.TryGetValue((store, item.ProductId), out var mappings))
        {
            return FrozenSet<string>.Empty;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mapping in mappings)
        {
            if (mapping.Product.Matches(item))
            {
                keys.UnionWith(mapping.EntitlementKeys);
            }
        }

        return keys;
    }

    /// <summary>Returns the union of the features of the entitlements. Unknown entitlement keys give nothing.</summary>
    /// <param name="entitlementKeys">The entitlement keys.</param>
    public IReadOnlySet<string> ResolveFeatures(IEnumerable<string> entitlementKeys)
    {
        ArgumentNullException.ThrowIfNull(entitlementKeys);
        var features = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in entitlementKeys)
        {
            if (entitlementsByKey.TryGetValue(key, out var entitlement))
            {
                features.UnionWith(entitlement.FeatureKeys);
            }
        }

        return features;
    }

    internal bool ContainsEntitlement(string key) => entitlementsByKey.ContainsKey(key);

    private static HashSet<string> UniqueKeys(IEnumerable<string> keys, string kind)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (!EntitlementKeys.IsValid(key))
            {
                throw Invalid($"The {kind} key '{key}' must match ^[a-z0-9][a-z0-9._-]{{0,63}}$.");
            }

            if (!set.Add(key))
            {
                throw Invalid($"The {kind} key '{key}' is defined twice.");
            }
        }

        return set;
    }

    private static void CheckReferences(IReadOnlyList<string> references, HashSet<string> known, string kind, string owner)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in references)
        {
            if (key is null || !known.Contains(key))
            {
                throw Invalid($"The {owner} names the unknown {kind} '{key}'.");
            }

            if (!seen.Add(key))
            {
                throw Invalid($"The {owner} names the {kind} '{key}' twice.");
            }
        }
    }

    private static StoreConfigurationException Invalid(string message) => new($"Invalid entitlement catalog: {message}");
}
