using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// PostgreSQL (Npgsql provider): <c>INSERT … ON CONFLICT</c>, <c>RETURNING</c>, a writable CTE and
/// <c>jsonb_array_elements</c>, and <c>SELECT … FOR UPDATE</c> on the chain row of the event history.
/// </summary>
internal sealed class PostgreSqlEntitlementsDialect : EntitlementsDialect
{
    public static readonly PostgreSqlEntitlementsDialect Instance = new();

    // Npgsql writes only UTC to timestamptz; reads give offset 0.
    private static readonly ValueConverter<DateTimeOffset, DateTimeOffset> Utc = new(v => v.ToUniversalTime(), v => v.ToUniversalTime());

    private PostgreSqlEntitlementsDialect()
    {
    }

    public override string ProviderName => "Npgsql.EntityFrameworkCore.PostgreSQL";

    public override string DisplayName => "PostgreSQL";

    public override string ModelMethodName => nameof(PostgreSqlEntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlementsForPostgreSql);

    public override string OrdinalCollation => "C";

    public override void ConfigureTime(PropertyBuilder property) => property.HasConversion(Utc);

    public override void ConfigureText(PropertyBuilder property, int? keyLength)
    {
    }

    public override void ConfigureJson(PropertyBuilder property) => property.HasColumnType("text");

    // SQL Server limits the length of the key columns, and SQLite stores the times as long.
    public override bool IsModelFor(IEntityType storeGrants) =>
        Size(storeGrants, nameof(StoreGrantEntity.SubjectId)) is null
        && ProviderType(storeGrants, nameof(StoreGrantEntity.ObservedAt)) == typeof(DateTimeOffset);

    protected override EntitlementsSql BuildSql(EntitlementsTables tables)
    {
        var sql = tables.Sql;
        var (grants, manual, catalog) = (tables.StoreGrants, tables.ManualGrants, tables.Catalog);

        // Compare-and-set (plan 4, 5.2): one statement; the conflict update runs only for the same
        // subject and a newer ObservedAt. RETURNING gives no row when nothing was written.
        // The chain ID is set on the first write that has one and never changes.
        string[] kept = ["id", "store", "store_key", "subject_type", "subject_id", "superseded_by"];
        var set = grants.Properties.Select(p => grants.Column(p)).Where(c => !kept.Contains(c.Name, StringComparer.Ordinal))
            .Select(c => c.Name == "chain_id" ? $"{c.Quoted} = COALESCE(g.{c.Quoted}, EXCLUDED.{c.Quoted})" : $"{c.Quoted} = EXCLUDED.{c.Quoted}");
        var upsert =
            $"INSERT INTO {grants.Name} AS g ({grants.ColumnList}) VALUES ({EntitlementsSql.Placeholders(grants.Properties.Count)}) " +
            $"ON CONFLICT ({grants.Quoted("store")}, {grants.Quoted("store_key")}) DO UPDATE SET {string.Join(", ", set)} " +
            $"WHERE g.{grants.Quoted("subject_type")} = EXCLUDED.{grants.Quoted("subject_type")} " +
            $"AND g.{grants.Quoted("subject_id")} = EXCLUDED.{grants.Quoted("subject_id")} " +
            $"AND g.{grants.Quoted("observed_at")} < EXCLUDED.{grants.Quoted("observed_at")} " +
            $"RETURNING (g.xmax = 0) AS {sql.DelimitIdentifier("Value")}";

        // Both tables in one statement, so an account deletion is atomic without a transaction.
        var delete =
            $"WITH m AS (DELETE FROM {manual.Name} WHERE {manual.Quoted("subject_type")} = {{0}} AND {manual.Quoted("subject_id")} = {{1}}) " +
            $"DELETE FROM {grants.Name} WHERE {grants.Quoted("subject_type")} = {{0}} AND {grants.Quoted("subject_id")} = {{1}}";

        // Admin queries (IEntitlementAdminQueries): line items are read from the JSON text column.
        // The keys are the camelCase names of LineItemDocument; a null value is not written, so ->> gives NULL.
        var (store, items, observed) = ($"g.{grants.Quoted("store")}", $"g.{grants.Quoted("items")}", $"g.{grants.Quoted("observed_at")}");
        string[] keys = [store, "(i.item ->> 'productId')", "(i.item ->> 'planId')", "(i.item ->> 'offerId')"];
        var observedProducts =
            $"SELECT {keys[0]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.Store))}, " +
            $"{keys[1]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.ProductId))}, " +
            $"{keys[2]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.PlanId))}, " +
            $"{keys[3]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.OfferId))}, " +
            $"max({observed}) AS {sql.DelimitIdentifier(nameof(ObservedProductRow.LastObservedAt))} " +
            $"FROM {grants.Name} AS g CROSS JOIN LATERAL jsonb_array_elements({items}::jsonb) AS i(item) " +
            $"GROUP BY {string.Join(", ", keys)} " +
            $"ORDER BY max({observed}) DESC, {string.Join(", ", keys.Select(k => $"{k} COLLATE \"C\" NULLS FIRST"))} " +
            "LIMIT {0}";

        var (chains, events) = (tables.Chains, tables.Events);
        return new EntitlementsSql
        {
            ChainColumns = chains.Properties,
            InsertChain = $"INSERT INTO {chains.Name} ({chains.ColumnList}) VALUES ({EntitlementsSql.Placeholders(chains.Properties.Count)}) ON CONFLICT DO NOTHING",
            LockChainProperties = [chains.Property("store"), chains.Property("chain_id")],
            LockChain = $"SELECT * FROM {chains.Name} WHERE {chains.Quoted("store")} = {{0}} AND {chains.Quoted("chain_id")} = {{1}} FOR UPDATE",
            EventColumns = events.Properties,
            InsertEvent = $"INSERT INTO {events.Name} ({events.ColumnList}) VALUES ({EntitlementsSql.Placeholders(events.Properties.Count)}) ON CONFLICT DO NOTHING",
            UpsertColumns = grants.Properties,
            UpsertStoreGrant = upsert,
            ManualColumns = manual.Properties,
            InsertManualGrant =
                $"INSERT INTO {manual.Name} ({manual.ColumnList}) VALUES ({EntitlementsSql.Placeholders(manual.Properties.Count)}) " +
                $"ON CONFLICT ({manual.Quoted("id")}) DO NOTHING",
            DeleteSubjectProperties = [grants.Property("subject_type"), grants.Property("subject_id")],
            DeleteSubject = delete,
            ObservedProducts = observedProducts,
            ProductFilter = new LineItemFilter(
                $"SELECT * FROM {grants.Name} AS g WHERE EXISTS (SELECT 1 FROM jsonb_array_elements({items}::jsonb) AS i(item) WHERE ",
                store,
                key => $"(i.item ->> '{key}')"),
            CatalogColumns = catalog.Properties,
            InsertCatalog =
                $"INSERT INTO {catalog.Name} ({catalog.ColumnList}) VALUES ({EntitlementsSql.Placeholders(catalog.Properties.Count)}) " +
                $"ON CONFLICT ({catalog.Quoted("id")}) DO NOTHING",
        };
    }
}
