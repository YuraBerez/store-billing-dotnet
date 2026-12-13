using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// SQLite: <c>INSERT … ON CONFLICT … RETURNING</c>, <c>json_each</c>, and times as <c>INTEGER</c>
/// microseconds since the Unix epoch (EF Core cannot compare or order <c>DateTimeOffset</c> text on
/// SQLite). SQLite has one write lock for each database file and no row locks; each statement is atomic.
/// </summary>
internal sealed class SqliteEntitlementsDialect : EntitlementsDialect
{
    public static readonly SqliteEntitlementsDialect Instance = new();

    private static readonly ValueConverter<DateTimeOffset, long> UnixMicroseconds = new(v => ToMicroseconds(v), v => FromMicroseconds(v));

    private SqliteEntitlementsDialect()
    {
    }

    public override string ProviderName => "Microsoft.EntityFrameworkCore.Sqlite";

    public override string DisplayName => "SQLite";

    public override string ModelMethodName => nameof(SqliteEntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlementsForSqlite);

    public override string OrdinalCollation => "BINARY";

    /// <summary>UTC microseconds since 1970-01-01, rounded down: the precision of PostgreSQL.</summary>
    public static long ToMicroseconds(DateTimeOffset value) => Math.DivRem(value.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks, 10, out var rest) - (rest < 0 ? 1 : 0);

    public static DateTimeOffset FromMicroseconds(long value) => new(DateTimeOffset.UnixEpoch.UtcTicks + (value * 10), TimeSpan.Zero);

    public override void ConfigureTime(PropertyBuilder property) => property.HasConversion(UnixMicroseconds);

    public override void ConfigureText(PropertyBuilder property, int? keyLength)
    {
    }

    public override void ConfigureJson(PropertyBuilder property)
    {
    }

    public override bool IsModelFor(IEntityType storeGrants) =>
        ProviderType(storeGrants, nameof(StoreGrantEntity.ObservedAt)) == typeof(long);

    /// <summary>
    /// Two statements as one atomic step: in the host's transaction when there is one, else in a
    /// transaction of the store. Without it, each DELETE commits alone.
    /// </summary>
    public override Task DeleteSubjectAsync(DbContext context, EntitlementsSql sql, EntitlementSubject subject, CancellationToken ct) =>
        EntitlementsTransactions.RunAtomicAsync(context, token => base.DeleteSubjectAsync(context, sql, subject, token), ct);

    /// <summary>The newest time comes as <c>INTEGER</c> microseconds.</summary>
    public override async Task<IReadOnlyList<ObservedProductRow>> ReadObservedProductsAsync(DbContext context, EntitlementsSql sql, int limit, CancellationToken ct)
    {
        var rows = await context.Database.SqlQueryRaw<SqliteObservedProductRow>(sql.ObservedProducts, limit).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(r => new ObservedProductRow
        {
            Store = r.Store,
            ProductId = r.ProductId,
            PlanId = r.PlanId,
            OfferId = r.OfferId,
            LastObservedAt = FromMicroseconds(r.LastObservedAt),
        }).ToArray();
    }

    protected override EntitlementsSql BuildSql(EntitlementsTables tables)
    {
        var sql = tables.Sql;
        var (grants, manual, catalog) = (tables.StoreGrants, tables.ManualGrants, tables.Catalog);

        // Compare-and-set: one statement, as on PostgreSQL. The id is not in the SET list, so the row
        // has the new id only after an insert. RETURNING gives no row when nothing was written.
        // The chain ID is set on the first write that has one and never changes.
        string[] kept = ["id", "store", "store_key", "subject_type", "subject_id", "superseded_by"];
        var set = grants.Properties.Select(p => grants.Column(p)).Where(c => !kept.Contains(c.Name, StringComparer.Ordinal))
            .Select(c => c.Name == "chain_id" ? $"{c.Quoted} = COALESCE(g.{c.Quoted}, excluded.{c.Quoted})" : $"{c.Quoted} = excluded.{c.Quoted}");
        var upsert =
            $"INSERT INTO {grants.Name} AS g ({grants.ColumnList}) VALUES ({EntitlementsSql.Placeholders(grants.Properties.Count)}) " +
            $"ON CONFLICT ({grants.Quoted("store")}, {grants.Quoted("store_key")}) DO UPDATE SET {string.Join(", ", set)} " +
            $"WHERE g.{grants.Quoted("subject_type")} = excluded.{grants.Quoted("subject_type")} " +
            $"AND g.{grants.Quoted("subject_id")} = excluded.{grants.Quoted("subject_id")} " +
            $"AND g.{grants.Quoted("observed_at")} < excluded.{grants.Quoted("observed_at")} " +
            $"RETURNING ({grants.Quoted("id")} = {grants.Placeholder("id")}) AS {sql.DelimitIdentifier("Value")}";

        // Two statements; DeleteSubjectAsync runs them as one atomic step.
        var delete =
            $"DELETE FROM {manual.Name} WHERE {manual.Quoted("subject_type")} = {{0}} AND {manual.Quoted("subject_id")} = {{1}}; " +
            $"DELETE FROM {grants.Name} WHERE {grants.Quoted("subject_type")} = {{0}} AND {grants.Quoted("subject_id")} = {{1}}";

        // Line items: the keys are the camelCase names of LineItemDocument; a missing key gives NULL.
        var (store, items, observed) = ($"g.{grants.Quoted("store")}", $"g.{grants.Quoted("items")}", $"g.{grants.Quoted("observed_at")}");
        static string Field(string name) => $"json_extract(i.value, '$.{name}')";
        string[] keys = [store, Field("productId"), Field("planId"), Field("offerId")];
        var observedProducts =
            $"SELECT {keys[0]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.Store))}, " +
            $"{keys[1]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.ProductId))}, " +
            $"{keys[2]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.PlanId))}, " +
            $"{keys[3]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.OfferId))}, " +
            $"max({observed}) AS {sql.DelimitIdentifier(nameof(ObservedProductRow.LastObservedAt))} " +
            $"FROM {grants.Name} AS g, json_each({items}) AS i " +
            $"GROUP BY {string.Join(", ", keys)} " +
            $"ORDER BY max({observed}) DESC, {string.Join(", ", keys.Select(k => $"{k} COLLATE BINARY NULLS FIRST"))} " +
            "LIMIT {0}";

        // No row locks: the store's own transaction starts with BEGIN IMMEDIATE (the default of
        // Microsoft.Data.Sqlite), so it holds the write lock of the database from the first read.
        var (chains, events) = (tables.Chains, tables.Events);
        return new EntitlementsSql
        {
            ChainColumns = chains.Properties,
            InsertChain = $"INSERT INTO {chains.Name} ({chains.ColumnList}) VALUES ({EntitlementsSql.Placeholders(chains.Properties.Count)}) ON CONFLICT DO NOTHING",
            LockChainProperties = [chains.Property("store"), chains.Property("chain_id")],
            LockChain = $"SELECT * FROM {chains.Name} WHERE {chains.Quoted("store")} = {{0}} AND {chains.Quoted("chain_id")} = {{1}}",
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
                $"SELECT * FROM {grants.Name} AS g WHERE EXISTS (SELECT 1 FROM json_each({items}) AS i WHERE ",
                store,
                Field),
            CatalogColumns = catalog.Properties,
            InsertCatalog =
                $"INSERT INTO {catalog.Name} ({catalog.ColumnList}) VALUES ({EntitlementsSql.Placeholders(catalog.Properties.Count)}) " +
                $"ON CONFLICT ({catalog.Quoted("id")}) DO NOTHING",
        };
    }

    /// <summary>A row of the observed products query on SQLite.</summary>
    private sealed class SqliteObservedProductRow
    {
        public string Store { get; set; } = "";

        public string ProductId { get; set; } = "";

        public string? PlanId { get; set; }

        public string? OfferId { get; set; }

        public long LastObservedAt { get; set; }
    }
}
