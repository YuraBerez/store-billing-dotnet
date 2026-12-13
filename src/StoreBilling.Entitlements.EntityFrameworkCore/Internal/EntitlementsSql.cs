using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// The SQL that LINQ cannot express (atomic upserts, JSON line items), built once for each model by
/// an <see cref="EntitlementsDialect"/> from the model metadata: schema, table and column names are
/// quoted by the provider, and every value is a parameter made by the type mapping of its column.
/// </summary>
internal sealed class EntitlementsSql
{
    /// <summary>The store grant properties in the order of the <see cref="UpsertStoreGrant"/> parameters.</summary>
    public required IReadOnlyList<IProperty> UpsertColumns { get; init; }

    public required string UpsertStoreGrant { get; init; }

    /// <summary>The manual grant properties in the order of the <see cref="InsertManualGrant"/> parameters.</summary>
    public required IReadOnlyList<IProperty> ManualColumns { get; init; }

    /// <summary>Inserts a manual grant; 0 rows when a grant with the same identifier is stored.</summary>
    public required string InsertManualGrant { get; init; }

    /// <summary>The subject type and ID properties, the parameters <c>{0}</c> and <c>{1}</c> of <see cref="DeleteSubject"/>.</summary>
    public required IReadOnlyList<IProperty> DeleteSubjectProperties { get; init; }

    public required string DeleteSubject { get; init; }

    /// <summary>Distinct products of all line items, newest first; parameter <c>{0}</c> is the limit.</summary>
    public required string ObservedProducts { get; init; }

    /// <summary>The catalog properties in the order of the <see cref="InsertCatalog"/> parameters.</summary>
    public required IReadOnlyList<IProperty> CatalogColumns { get; init; }

    /// <summary>Inserts the catalog row; 0 rows when it is stored.</summary>
    public required string InsertCatalog { get; init; }

    /// <summary>The chain properties in the order of the <see cref="InsertChain"/> parameters.</summary>
    public required IReadOnlyList<IProperty> ChainColumns { get; init; }

    /// <summary>Inserts a chain row; 0 rows when a row with the same (store, chain ID) is stored.</summary>
    public required string InsertChain { get; init; }

    /// <summary>The store and chain ID properties, the parameters <c>{0}</c> and <c>{1}</c> of <see cref="LockChain"/>.</summary>
    public required IReadOnlyList<IProperty> LockChainProperties { get; init; }

    /// <summary>Selects the chain row by (store, chain ID) and locks it until the transaction ends.</summary>
    public required string LockChain { get; init; }

    /// <summary>The event properties in the order of the <see cref="InsertEvent"/> parameters.</summary>
    public required IReadOnlyList<IProperty> EventColumns { get; init; }

    /// <summary>Inserts an event; 0 rows when an event with the same (chain row, type, time) is stored.</summary>
    public required string InsertEvent { get; init; }

    /// <summary>The parts of <see cref="StoreGrantsWithProducts"/>.</summary>
    public required LineItemFilter ProductFilter { get; init; }

    /// <summary>
    /// A composable query of the store grants rows with a line item that one of the products matches
    /// (the same store, product, and the plan and offer when they are set), with its parameter values.
    /// </summary>
    public (string Sql, object[] Parameters) StoreGrantsWithProducts(IEnumerable<ProductRef> products)
    {
        var values = new List<object>();
        var conditions = new List<string>();
        foreach (var product in products)
        {
            var parts = new List<string> { $"{ProductFilter.StoreColumn} = {Next(product.Store.ToString())}", $"{ProductFilter.Field("productId")} = {Next(product.ProductId)}" };
            if (product.PlanId is not null)
            {
                parts.Add($"{ProductFilter.Field("planId")} = {Next(product.PlanId)}");
            }

            if (product.OfferId is not null)
            {
                parts.Add($"{ProductFilter.Field("offerId")} = {Next(product.OfferId)}");
            }

            conditions.Add("(" + string.Join(" AND ", parts) + ")");
        }

        return (ProductFilter.Select + string.Join(" OR ", conditions) + ")", values.ToArray());

        string Next(string value)
        {
            values.Add(value);
            return Placeholder(values.Count - 1);
        }
    }

    /// <summary>Makes the parameters <c>{0}</c>, <c>{1}</c>… from the values of <paramref name="entity"/> for the properties, in their order.</summary>
    public static DbParameter[] Parameters(DbContext context, IReadOnlyList<IProperty> properties, object entity) =>
        Parameters(context, properties, properties.Select(p => p.PropertyInfo!.GetValue(entity)).ToArray());

    /// <summary>Makes the parameters <c>{0}</c>, <c>{1}</c>… with the type mapping (and value converter) of the column of each property.</summary>
    public static DbParameter[] Parameters(DbContext context, IReadOnlyList<IProperty> properties, params object?[] values)
    {
        using var command = context.Database.GetDbConnection().CreateCommand();
        var parameters = new DbParameter[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var property = properties[i];
            var mapping = property.GetTableColumnMappings().First().TypeMapping;
            parameters[i] = mapping.CreateParameter(command, "p" + i.ToString(CultureInfo.InvariantCulture), values[i], property.IsNullable);
        }

        return parameters;
    }

    /// <summary>The placeholder <c>{index}</c> of a raw SQL parameter.</summary>
    public static string Placeholder(int index) => "{" + index.ToString(CultureInfo.InvariantCulture) + "}";

    /// <summary>The placeholders <c>{0}, {1}, …</c> for <paramref name="count"/> parameters.</summary>
    public static string Placeholders(int count) => string.Join(", ", Enumerable.Range(0, count).Select(Placeholder));
}

/// <summary>
/// The dialect parts of <see cref="EntitlementsSql.StoreGrantsWithProducts"/>: the query up to the
/// open <c>EXISTS (… WHERE</c>, the store column, and the SQL of a line item field.
/// </summary>
internal sealed record LineItemFilter(string Select, string StoreColumn, Func<string, string> Field);

/// <summary>A row of <see cref="EntitlementsSql.ObservedProducts"/>.</summary>
internal sealed class ObservedProductRow
{
    public string Store { get; set; } = "";

    public string ProductId { get; set; } = "";

    public string? PlanId { get; set; }

    public string? OfferId { get; set; }

    public DateTimeOffset LastObservedAt { get; set; }
}
