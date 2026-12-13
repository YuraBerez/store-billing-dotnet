using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// SQL Server 2019 or later and Azure SQL Database: a binary collation on every text column (ordinal,
/// case-sensitive, as on PostgreSQL), length limits on the indexed keys (the index key limit is 1700
/// bytes), <c>datetimeoffset(6)</c>, <c>OPENJSON</c>, and batches with <c>TRY … CATCH</c> instead of <c>ON CONFLICT</c>.
/// </summary>
internal sealed class SqlServerEntitlementsDialect : EntitlementsDialect
{
    public const string BinaryCollation = "Latin1_General_100_BIN2";

    public static readonly SqlServerEntitlementsDialect Instance = new();

    // UTC, cut to microseconds: the precision of PostgreSQL, so the compare-and-set on observed_at gives the same result.
    private static readonly ValueConverter<DateTimeOffset, DateTimeOffset> UtcMicroseconds = new(
        v => new DateTimeOffset(v.UtcTicks - (v.UtcTicks % 10), TimeSpan.Zero),
        v => v.ToUniversalTime());

    private SqlServerEntitlementsDialect()
    {
    }

    public override string ProviderName => "Microsoft.EntityFrameworkCore.SqlServer";

    public override string DisplayName => "SQL Server";

    public override string ModelMethodName => nameof(SqlServerEntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlementsForSqlServer);

    public override string OrdinalCollation => BinaryCollation;

    public override void ConfigureTime(PropertyBuilder property) => property.HasConversion(UtcMicroseconds).HasPrecision(6);

    public override void ConfigureText(PropertyBuilder property, int? keyLength)
    {
        property.UseCollation(BinaryCollation);
        if (keyLength is { } length)
        {
            property.HasMaxLength(length);
        }
    }

    public override void ConfigureJson(PropertyBuilder property)
    {
    }

    public override bool IsModelFor(IEntityType storeGrants) =>
        Size(storeGrants, nameof(StoreGrantEntity.SubjectId)) == EntitlementsModel.SubjectIdLength
        && ProviderType(storeGrants, nameof(StoreGrantEntity.ObservedAt)) == typeof(DateTimeOffset);

    public override void CheckKeyLengths(string? storeKey, EntitlementSubject subject, string paramName)
    {
        Check(storeKey, EntitlementsModel.StoreKeyLength, "store key");
        Check(subject.Type, EntitlementsModel.SubjectTypeLength, "subject type");
        Check(subject.Id, EntitlementsModel.SubjectIdLength, "subject ID");

        void Check(string? value, int max, string name)
        {
            if (value is not null && value.Length > max)
            {
                throw new ArgumentException($"The {name} is longer than {max} characters, the limit of the SQL Server store.", paramName);
            }
        }
    }

    /// <summary>The batch returns its result in the output parameter, not in a result set.</summary>
    public override async Task<bool?> UpsertStoreGrantAsync(DbContext context, EntitlementsSql sql, StoreGrantEntity row, CancellationToken ct)
    {
        var parameters = EntitlementsSql.Parameters(context, sql.UpsertColumns, row);
        await using var command = context.Database.GetDbConnection().CreateCommand();
        var written = command.CreateParameter();
        written.ParameterName = "written";
        written.DbType = DbType.Boolean;
        written.Direction = ParameterDirection.Output;
        await context.Database.ExecuteSqlRawAsync(sql.UpsertStoreGrant, [.. parameters, written], ct).ConfigureAwait(false);
        return written.Value is bool inserted ? inserted : null;
    }

    protected override EntitlementsSql BuildSql(EntitlementsTables tables)
    {
        var sql = tables.Sql;
        var (grants, manual, catalog) = (tables.StoreGrants, tables.ManualGrants, tables.Catalog);
        var written = EntitlementsSql.Placeholder(grants.Properties.Count);

        string Is(TableSql table, string column) => $"{table.Quoted(column)} = {table.Placeholder(column)}";
        var key = $"{Is(grants, "store")} AND {Is(grants, "store_key")}";

        // Every statement that finds store grants by (store, store_key) seeks the unique index. Without the
        // hint the optimizer can seek the subject index instead (the subject is in the predicate too), and
        // that seek reads the subject index entries of other sessions' new rows. An insert writes the
        // subject index before the unique index, so the two orders deadlock (error 1205).
        var uniqueIndex = UniqueKeyIndexName(grants);
        var seek = $"FORCESEEK ({sql.DelimitIdentifier(uniqueIndex)} ({grants.Quoted("store")}, {grants.Quoted("store_key")}))";
        var seekKey = $"WITH ({seek})";

        // The deletion takes X on the unique index entry at once, not U and then X. Under locking READ
        // COMMITTED (READ_COMMITTED_SNAPSHOT OFF), a reader holds S on that entry (S and U are compatible)
        // while it reads the row; the deletion holds X on the row and could not convert U to X (error 1205).
        var seekKeyForDelete = $"WITH ({seek}, ROWLOCK, XLOCK)";

        // Compare-and-set: an insert, and on a duplicate key (2601, 2627) the conditional update. The insert
        // locks only its own key: a parallel insert of the same key waits for it, then gets the duplicate
        // and goes to the update; other keys do not wait (no key-range lock). XACT_ABORT OFF (for this batch
        // only) keeps the host's transaction usable after the caught duplicate. A second pass covers a row
        // that a subject deletion removed between the two statements.
        string[] kept = ["id", "store", "store_key", "subject_type", "subject_id", "superseded_by"];
        var set = grants.Properties.Select(p => grants.Column(p)).Where(c => !kept.Contains(c.Name, StringComparer.Ordinal))
            .Select(c => c.Name == "chain_id"
                ? $"{c.Quoted} = COALESCE(g.{c.Quoted}, {grants.Placeholder(c.Name)})"
                : $"{c.Quoted} = {grants.Placeholder(c.Name)}");
        var upsert = RetryDeadlocks(
            "SET NOCOUNT ON; SET XACT_ABORT OFF; DECLARE @try int;",
            $"SET {written} = NULL; SET @try = 0; " +
            $"WHILE {written} IS NULL AND @try < 2 BEGIN " +
            "SET @try += 1; " +
            $"BEGIN TRY INSERT INTO {grants.Name} ({grants.ColumnList}) VALUES ({EntitlementsSql.Placeholders(grants.Properties.Count)}); " +
            $"SET {written} = 1; END TRY BEGIN CATCH " +
            "IF ERROR_NUMBER() NOT IN (2601, 2627) THROW; " +
            $"UPDATE g SET {string.Join(", ", set)} FROM {grants.Name} AS g {seekKey} WHERE {key} AND {Is(grants, "subject_type")} AND {Is(grants, "subject_id")} " +
            $"AND {grants.Quoted("observed_at")} < {grants.Placeholder("observed_at")}; " +
            $"IF @@ROWCOUNT = 1 BEGIN SET {written} = 0; END " +
            $"ELSE IF EXISTS (SELECT 1 FROM {grants.Name} {seekKey} WHERE {key}) BREAK; " +
            "END CATCH END;",
            ownTransaction: false);

        // Both tables in one batch: its own transaction only when the host has none (@@TRANCOUNT = 0).
        // XACT_ABORT rolls it back also after a command timeout or a cancel, which do not run CATCH.
        // The store grants are found through the unique index only (seekKey): the deletion locks the exact
        // index entries of the rows that it deletes, never the entries of a parallel insert.
        var (storeColumn, keyColumn) = (grants.Column(grants.Property("store")), grants.Column(grants.Property("store_key")));
        var delete = RetryDeadlocks(
            $"DECLARE @keys TABLE ({storeColumn.Quoted} nvarchar({EntitlementsModel.StoreLength}) COLLATE {BinaryCollation}, " +
            $"{keyColumn.Quoted} nvarchar({EntitlementsModel.StoreKeyLength}) COLLATE {BinaryCollation});",
            $"DELETE FROM {manual.Name} WHERE {manual.Quoted("subject_type")} = {{0}} AND {manual.Quoted("subject_id")} = {{1}}; " +
            "DELETE FROM @keys; " +
            $"INSERT INTO @keys SELECT {storeColumn.Quoted}, {keyColumn.Quoted} FROM {grants.Name} WHERE {grants.Quoted("subject_type")} = {{0}} AND {grants.Quoted("subject_id")} = {{1}}; " +
            $"DELETE g FROM {grants.Name} AS g {seekKeyForDelete} INNER JOIN @keys AS k ON g.{storeColumn.Quoted} = k.{storeColumn.Quoted} AND g.{keyColumn.Quoted} = k.{keyColumn.Quoted} " +
            $"WHERE g.{grants.Quoted("subject_type")} = {{0}} AND g.{grants.Quoted("subject_id")} = {{1}};",
            ownTransaction: true);

        // Line items: OPENJSON columns get the database collation (often case-insensitive), so each
        // value is compared, grouped and ordered with the binary collation.
        var (store, items, observed) = ($"g.{grants.Quoted("store")}", $"g.{grants.Quoted("items")}", $"g.{grants.Quoted("observed_at")}");
        var lineItems =
            $"OPENJSON({items}) WITH ({sql.DelimitIdentifier("productId")} nvarchar(max) '$.productId', " +
            $"{sql.DelimitIdentifier("planId")} nvarchar(max) '$.planId', {sql.DelimitIdentifier("offerId")} nvarchar(max) '$.offerId') AS i";
        string Field(string name) => $"i.{sql.DelimitIdentifier(name)} COLLATE {BinaryCollation}";
        string[] keys = [store, Field("productId"), Field("planId"), Field("offerId")];
        var observedProducts =
            $"SELECT {keys[0]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.Store))}, " +
            $"{keys[1]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.ProductId))}, " +
            $"{keys[2]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.PlanId))}, " +
            $"{keys[3]} AS {sql.DelimitIdentifier(nameof(ObservedProductRow.OfferId))}, " +
            $"MAX({observed}) AS {sql.DelimitIdentifier(nameof(ObservedProductRow.LastObservedAt))} " +
            $"FROM {grants.Name} AS g CROSS APPLY {lineItems} " +
            $"GROUP BY {string.Join(", ", keys)} " +
            $"ORDER BY MAX({observed}) DESC, {string.Join(", ", keys)} " +
            "OFFSET 0 ROWS FETCH NEXT {0} ROWS ONLY";

        // The chain row of the event history: inserted if missing, then read with an update lock that
        // the transaction holds to its end (HOLDLOCK keeps it also under READ COMMITTED).
        var (chains, events) = (tables.Chains, tables.Events);
        return new EntitlementsSql
        {
            ChainColumns = chains.Properties,
            InsertChain = InsertIfMissing(chains),
            LockChainProperties = [chains.Property("store"), chains.Property("chain_id")],
            LockChain = $"SELECT * FROM {chains.Name} WITH (UPDLOCK, HOLDLOCK, ROWLOCK) WHERE {chains.Quoted("store")} = {{0}} AND {chains.Quoted("chain_id")} = {{1}}",
            EventColumns = events.Properties,
            InsertEvent = InsertIfMissing(events),
            UpsertColumns = grants.Properties,
            UpsertStoreGrant = upsert,
            ManualColumns = manual.Properties,
            InsertManualGrant = InsertIfMissing(manual),
            DeleteSubjectProperties = [grants.Property("subject_type"), grants.Property("subject_id")],
            DeleteSubject = delete,
            ObservedProducts = observedProducts,
            ProductFilter = new LineItemFilter($"SELECT * FROM {grants.Name} AS g WHERE EXISTS (SELECT 1 FROM {lineItems} WHERE ", store, Field),
            CatalogColumns = catalog.Properties,
            InsertCatalog = InsertIfMissing(catalog),
        };

        // A second guard for a deadlock victim (error 1205) that the lock order above does not prevent.
        // When the host has no transaction, the batch owns the work: it rolls back and runs it again
        // (at most 5 times). Inside a host transaction, SQL Server has rolled back the host's
        // transaction, so the error goes to the host.
        static string RetryDeadlocks(string declarations, string body, bool ownTransaction) =>
            declarations + " DECLARE @own bit = CASE WHEN @@TRANCOUNT = 0 THEN 1 ELSE 0 END, @attempt int = 0, @done bit = 0; " +
            (ownTransaction ? "IF @own = 1 SET XACT_ABORT ON; " : "") +
            "WHILE @done = 0 BEGIN BEGIN TRY " +
            (ownTransaction ? "IF @own = 1 BEGIN TRANSACTION; " : "") +
            body + " " +
            (ownTransaction ? "IF @own = 1 COMMIT TRANSACTION; " : "") +
            "SET @done = 1; END TRY BEGIN CATCH " +
            "IF @own = 1 AND XACT_STATE() <> 0 ROLLBACK TRANSACTION; " +
            "IF @own = 0 OR ERROR_NUMBER() <> 1205 OR @attempt >= 5 THROW; " +
            "SET @attempt += 1; END CATCH END";

        // The unique index on exactly (store, store_key), in this column order: the one that FORCESEEK names.
        static string UniqueKeyIndexName(TableSql grants)
        {
            var entity = (IEntityType)grants.Properties[0].DeclaringType;
            string[] columns = ["store", "store_key"];
            var index = entity.GetIndexes().FirstOrDefault(i =>
                i.IsUnique && i.Properties.Select(p => grants.Column(p).Name).SequenceEqual(columns, StringComparer.Ordinal));
            return index?.GetDatabaseName()
                ?? throw new StoreConfigurationException(
                    "The store grants table has no unique index on (store, store_key). Call modelBuilder.ApplyStoreBillingEntitlementsForSqlServer() in OnModelCreating and do not change its indexes.");
        }

        // A duplicate key (2601, 2627) gives 0 rows; the host's transaction stays usable.
        static string InsertIfMissing(TableSql table) =>
            "SET XACT_ABORT OFF; " +
            $"BEGIN TRY INSERT INTO {table.Name} ({table.ColumnList}) VALUES ({EntitlementsSql.Placeholders(table.Properties.Count)}); END TRY " +
            "BEGIN CATCH IF ERROR_NUMBER() NOT IN (2601, 2627) THROW; END CATCH";
    }
}
