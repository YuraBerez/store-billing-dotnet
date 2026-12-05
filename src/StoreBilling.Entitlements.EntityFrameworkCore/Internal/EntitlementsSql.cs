using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// The SQL that LINQ cannot express (<c>INSERT … ON CONFLICT</c>, JSON line items), built once for each
/// model from its metadata: schema, table and column names are quoted by the provider, and every
/// value is a parameter made by the type mapping of its column.
/// </summary>
internal sealed class EntitlementsSql
{
    public const string NpgsqlProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";

    private static readonly ConditionalWeakTable<IModel, EntitlementsSql> Cache = new();

    private readonly string storeGrantsSelect;
    private readonly string storeColumn;

    private EntitlementsSql(DbContext context)
    {
        var sql = context.GetService<ISqlGenerationHelper>();
        var grants = Table<StoreGrantEntity>(context, sql);
        var manual = Table<ManualGrantEntity>(context, sql);
        var catalog = Table<CatalogEntity>(context, sql);

        // Compare-and-set (plan 4, 5.2): one statement; the conflict update runs only for the same
        // subject and a newer ObservedAt. RETURNING gives no row when nothing was written.
        UpsertColumns = grants.Properties;
        string[] kept = ["id", "store", "store_key", "subject_type", "subject_id", "superseded_by"];
        var set = grants.Properties.Select(p => grants.Column(p)).Where(c => !kept.Contains(c.Name, StringComparer.Ordinal))
            .Select(c => $"{c.Quoted} = EXCLUDED.{c.Quoted}");
        UpsertStoreGrant =
            $"INSERT INTO {grants.Name} AS g ({grants.ColumnList}) VALUES ({Placeholders(grants.Properties.Count)}) " +
            $"ON CONFLICT ({grants.Quoted("store")}, {grants.Quoted("store_key")}) DO UPDATE SET {string.Join(", ", set)} " +
            $"WHERE g.{grants.Quoted("subject_type")} = EXCLUDED.{grants.Quoted("subject_type")} " +
            $"AND g.{grants.Quoted("subject_id")} = EXCLUDED.{grants.Quoted("subject_id")} " +
            $"AND g.{grants.Quoted("observed_at")} < EXCLUDED.{grants.Quoted("observed_at")} " +
            $"RETURNING (g.xmax = 0) AS {sql.DelimitIdentifier("Value")}";

        ManualColumns = manual.Properties;
        InsertManualGrant =
            $"INSERT INTO {manual.Name} ({manual.ColumnList}) VALUES ({Placeholders(manual.Properties.Count)}) " +
            $"ON CONFLICT ({manual.Quoted("id")}) DO NOTHING";

        // Both tables in one statement, so an account deletion is atomic without a transaction.
        DeleteSubjectProperties = [grants.Property("subject_type"), grants.Property("subject_id")];
        DeleteSubject =
            $"WITH m AS (DELETE FROM {manual.Name} WHERE {manual.Quoted("subject_type")} = {{0}} AND {manual.Quoted("subject_id")} = {{1}}) " +
            $"DELETE FROM {grants.Name} WHERE {grants.Quoted("subject_type")} = {{0}} AND {grants.Quoted("subject_id")} = {{1}}";

        // Admin queries (IEntitlementAdminQueries): line items are read from the JSON text column.
        // The keys are the camelCase names of LineItemDocument; a null value is not written, so ->> gives NULL.
        var (store, items, observed) = ($"g.{grants.Quoted("store")}", $"g.{grants.Quoted("items")}", $"g.{grants.Quoted("observed_at")}");
        string[] keys = [store, "(i.item ->> 'productId')", "(i.item ->> 'planId')", "(i.item ->> 'offerId')"];
        ObservedProducts =
            $"SELECT {keys[0]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.Store))}, " +
            $"{keys[1]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.ProductId))}, " +
            $"{keys[2]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.PlanId))}, " +
            $"{keys[3]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.OfferId))}, " +
            $"max({observed}) AS {sql.DelimitIdentifier(nameof(ObservedProductRow.LastObservedAt))} " +
            $"FROM {grants.Name} AS g CROSS JOIN LATERAL jsonb_array_elements({items}::jsonb) AS i(item) " +
            $"GROUP BY {string.Join(", ", keys)} " +
            $"ORDER BY max({observed}) DESC, {string.Join(", ", keys.Select(k => $"{k} COLLATE \"C\" NULLS FIRST"))} " +
            "LIMIT {0}";
        storeGrantsSelect = $"SELECT * FROM {grants.Name} AS g WHERE EXISTS (SELECT 1 FROM jsonb_array_elements({items}::jsonb) AS i(item) WHERE ";
        storeColumn = store;

        CatalogColumns = catalog.Properties;
        InsertCatalog =
            $"INSERT INTO {catalog.Name} ({catalog.ColumnList}) VALUES ({Placeholders(catalog.Properties.Count)}) " +
            $"ON CONFLICT ({catalog.Quoted("id")}) DO NOTHING";
    }

    /// <summary>The store grant properties in the order of the <see cref="UpsertStoreGrant"/> parameters.</summary>
    public IReadOnlyList<IProperty> UpsertColumns { get; }

    public string UpsertStoreGrant { get; }

    /// <summary>The manual grant properties in the order of the <see cref="InsertManualGrant"/> parameters.</summary>
    public IReadOnlyList<IProperty> ManualColumns { get; }

    public string InsertManualGrant { get; }

    public IReadOnlyList<IProperty> DeleteSubjectProperties { get; }

    public string DeleteSubject { get; }

    /// <summary>Distinct products of all line items, newest first; parameter <c>{0}</c> is the limit. Rows: <see cref="ObservedProductRow"/>.</summary>
    public string ObservedProducts { get; }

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
            var parts = new List<string> { $"{storeColumn} = {Next(product.Store.ToString())}", $"(i.item ->> 'productId') = {Next(product.ProductId)}" };
            if (product.PlanId is not null)
            {
                parts.Add($"(i.item ->> 'planId') = {Next(product.PlanId)}");
            }

            if (product.OfferId is not null)
            {
                parts.Add($"(i.item ->> 'offerId') = {Next(product.OfferId)}");
            }

            conditions.Add("(" + string.Join(" AND ", parts) + ")");
        }

        return (storeGrantsSelect + string.Join(" OR ", conditions) + ")", values.ToArray());

        string Next(string value)
        {
            values.Add(value);
            return "{" + (values.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
        }
    }

    /// <summary>The catalog properties in the order of the <see cref="InsertCatalog"/> parameters.</summary>
    public IReadOnlyList<IProperty> CatalogColumns { get; }

    public string InsertCatalog { get; }

    /// <summary>Checks the provider and the model, then returns the SQL of the model.</summary>
    /// <exception cref="StoreConfigurationException">The provider is not PostgreSQL, or the model has no entitlements tables.</exception>
    public static EntitlementsSql For(DbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var provider = context.Database.ProviderName;
        if (!string.Equals(provider, NpgsqlProvider, StringComparison.Ordinal))
        {
            throw new StoreConfigurationException(
                $"The entitlements EF Core store supports only PostgreSQL ({NpgsqlProvider}); the context uses '{provider}'. Write an own IEntitlementStore for another database.");
        }

        var model = context.Model;
        if (model.FindEntityType(typeof(StoreGrantEntity)) is null
            || model.FindEntityType(typeof(ManualGrantEntity)) is null
            || model.FindEntityType(typeof(CatalogEntity)) is null)
        {
            throw new StoreConfigurationException(
                $"The model of {context.GetType().Name} has no entitlements tables. Call modelBuilder.{nameof(EntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlements)}() in OnModelCreating.");
        }

        return Cache.GetValue(model, _ => new EntitlementsSql(context));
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
            parameters[i] = mapping.CreateParameter(command, "p" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), values[i], property.IsNullable);
        }

        return parameters;
    }

    private static string Placeholders(int count) =>
        string.Join(", ", Enumerable.Range(0, count).Select(i => "{" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}"));

    private static TableSql Table<TEntity>(DbContext context, ISqlGenerationHelper sql)
    {
        var entity = context.Model.FindEntityType(typeof(TEntity))!;
        var table = entity.GetTableMappings().Single().Table;
        var properties = entity.GetProperties().ToArray();
        return new TableSql(sql.DelimitIdentifier(table.Name, table.Schema), properties, sql);
    }

    private sealed class TableSql(string name, IReadOnlyList<IProperty> properties, ISqlGenerationHelper sql)
    {
        public string Name { get; } = name;

        public IReadOnlyList<IProperty> Properties { get; } = properties;

        public string ColumnList => string.Join(", ", Properties.Select(p => Column(p).Quoted));

        public (string Name, string Quoted) Column(IProperty property)
        {
            var column = property.GetTableColumnMappings().First().Column.Name;
            return (column, sql.DelimitIdentifier(column));
        }

        public IProperty Property(string column) => Properties.Single(p => Column(p).Name == column);

        public string Quoted(string column) => Column(Property(column)).Quoted;
    }
}

/// <summary>A row of <see cref="EntitlementsSql.ObservedProducts"/>.</summary>
internal sealed class ObservedProductRow
{
    public string Store { get; set; } = "";

    public string ProductId { get; set; } = "";

    public string? PlanId { get; set; }

    public string? OfferId { get; set; }

    public DateTimeOffset LastObservedAt { get; set; }
}
