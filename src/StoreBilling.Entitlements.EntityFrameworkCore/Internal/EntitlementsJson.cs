using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// The JSON of the <c>items</c> and <c>definition</c> columns. Own document types, so a change of a
/// public record does not change the stored format; a source-generated context, no reflection.
/// </summary>
internal static class EntitlementsJson
{
    public static string WriteItems(IReadOnlyList<LineItem> items) =>
        JsonSerializer.Serialize(items.Select(LineItemDocument.From).ToList(), EntitlementsJsonContext.Default.ListLineItemDocument);

    public static IReadOnlyList<LineItem> ReadItems(string json) =>
        (JsonSerializer.Deserialize(json, EntitlementsJsonContext.Default.ListLineItemDocument) ?? []).Select(d => d.ToItem()).ToArray();

    /// <summary>Writes the definitions of the catalog (not its version). <paramref name="sorted"/> orders them by key, to compare two catalogs.</summary>
    public static string WriteCatalog(EntitlementCatalog catalog, bool sorted = false)
    {
        var features = catalog.Features.Select(f => new FeatureDocument { Key = f.Key, DisplayName = f.DisplayName });
        var entitlements = catalog.Entitlements.Select(e => new EntitlementDocument { Key = e.Key, DisplayName = e.DisplayName, FeatureKeys = [.. e.FeatureKeys] });
        var products = catalog.Products.Select(p => new ProductDocument
        {
            Store = p.Product.Store,
            ProductId = p.Product.ProductId,
            PlanId = p.Product.PlanId,
            OfferId = p.Product.OfferId,
            DisplayName = p.DisplayName,
            EntitlementKeys = [.. p.EntitlementKeys],
        });
        if (sorted)
        {
            features = features.OrderBy(f => f.Key, StringComparer.Ordinal);
            entitlements = entitlements.OrderBy(e => e.Key, StringComparer.Ordinal)
                .Select(e => { e.FeatureKeys.Sort(StringComparer.Ordinal); return e; });
            products = products.OrderBy(p => p.Store).ThenBy(p => p.ProductId, StringComparer.Ordinal)
                .ThenBy(p => p.PlanId, StringComparer.Ordinal).ThenBy(p => p.OfferId, StringComparer.Ordinal)
                .Select(p => { p.EntitlementKeys.Sort(StringComparer.Ordinal); return p; });
        }

        var document = new CatalogDocument { Features = [.. features], Entitlements = [.. entitlements], Products = [.. products] };
        return JsonSerializer.Serialize(document, EntitlementsJsonContext.Default.CatalogDocument);
    }

    /// <exception cref="StoreConfigurationException">The stored catalog is not valid.</exception>
    public static EntitlementCatalog ReadCatalog(string json, string version)
    {
        CatalogDocument? document;
        try
        {
            document = JsonSerializer.Deserialize(json, EntitlementsJsonContext.Default.CatalogDocument);
        }
        catch (JsonException e)
        {
            throw new StoreConfigurationException("The stored entitlement catalog is not valid JSON.", e);
        }

        document ??= new CatalogDocument();
        return EntitlementCatalog.Create(
            document.Features.Select(f => new FeatureDefinition(f.Key) { DisplayName = f.DisplayName }),
            document.Entitlements.Select(e => new EntitlementDefinition(e.Key) { DisplayName = e.DisplayName, FeatureKeys = e.FeatureKeys }),
            document.Products.Select(p => new ProductMapping(new ProductRef { Store = p.Store, ProductId = p.ProductId, PlanId = p.PlanId, OfferId = p.OfferId })
            {
                DisplayName = p.DisplayName,
                EntitlementKeys = p.EntitlementKeys,
            }),
            version);
    }
}

internal sealed class LineItemDocument
{
    public string ProductId { get; set; } = "";

    public int Quantity { get; set; } = 1;

    public string? PurchaseOptionId { get; set; }

    public string? OfferId { get; set; }

    public string? PlanId { get; set; }

    public DateTimeOffset? ExpiresAt { get; set; }

    public static LineItemDocument From(LineItem item) => new()
    {
        ProductId = item.ProductId,
        Quantity = item.Quantity,
        PurchaseOptionId = item.PurchaseOptionId,
        OfferId = item.OfferId,
        PlanId = item.PlanId,
        ExpiresAt = item.ExpiresAt?.ToUniversalTime(),
    };

    public LineItem ToItem() => new()
    {
        ProductId = ProductId,
        Quantity = Quantity,
        PurchaseOptionId = PurchaseOptionId,
        OfferId = OfferId,
        PlanId = PlanId,
        ExpiresAt = ExpiresAt?.ToUniversalTime(),
    };
}

internal sealed class CatalogDocument
{
    public List<FeatureDocument> Features { get; set; } = [];

    public List<EntitlementDocument> Entitlements { get; set; } = [];

    public List<ProductDocument> Products { get; set; } = [];
}

internal sealed class FeatureDocument
{
    public string Key { get; set; } = "";

    public string? DisplayName { get; set; }
}

internal sealed class EntitlementDocument
{
    public string Key { get; set; } = "";

    public string? DisplayName { get; set; }

    public List<string> FeatureKeys { get; set; } = [];
}

internal sealed class ProductDocument
{
    public Store Store { get; set; }

    public string ProductId { get; set; } = "";

    public string? PlanId { get; set; }

    public string? OfferId { get; set; }

    public string? DisplayName { get; set; }

    public List<string> EntitlementKeys { get; set; } = [];
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(List<LineItemDocument>))]
[JsonSerializable(typeof(CatalogDocument))]
internal sealed partial class EntitlementsJsonContext : JsonSerializerContext;
