# Plan: EF Core entitlements store for PostgreSQL, SQL Server and SQLite (#66)

Status: IMPLEMENTED (plan approved with changes at round 1; deviations at the end).
Issue: #66 (SQL Server support for the EF Core entitlements store), extended by maintainer
decisions: PostgreSQL also moves to its own package, and SQLite is a third provider.
Decision record: [ADR-0009](../adr/0009-ef-core-provider-packages.md).

## Implementation plan

### 1. Package layout

| Package | Content | Dependencies |
|---|---|---|
| `StoreBilling.Entitlements.EntityFrameworkCore` (core, changed) | Internal entities, model builder core, the two stores as abstract public base classes, the internal SQL dialect seam, the shared DI helper | `StoreBilling.Entitlements`, `Microsoft.EntityFrameworkCore.Relational` (8.0.10 / 10.0.0, unchanged) |
| `StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql` (new) | PostgreSQL dialect (the current SQL, moved without a change), model method, store classes, DI method | core only |
| `StoreBilling.Entitlements.EntityFrameworkCore.SqlServer` (new) | SQL Server 2019+ and Azure SQL Database dialect, model method, store classes, DI method | core only |
| `StoreBilling.Entitlements.EntityFrameworkCore.Sqlite` (new) | SQLite dialect, model method, store classes, DI method | core only |

No package references a database driver or an EF Core provider. No dialect needs a provider API at
compile time: the SQL is text, and the model settings (`UseCollation`, `HasPrecision`, value
converters) are in `Microsoft.EntityFrameworkCore.Relational`. The host brings its provider, as
today (ADR-0007). Thus a PostgreSQL host gets no SQL Server or SQLite package, and a SQLite host
can use its own SQLite native library (for example SQLCipher) without a conflict. See Q3.

### 2. The dialect seam

**Decision: an internal abstract class in the core, with `InternalsVisibleTo` for the three
provider assemblies.** Not a public type.

```csharp
// core: Internal/EntitlementsDialect.cs
internal abstract class EntitlementsDialect
{
    internal abstract string ProviderName { get; }      // the EF provider name that the dialect accepts
    internal abstract string DisplayName { get; }       // "PostgreSQL", "SQL Server", "SQLite" (messages)
    internal abstract string ModelMethodName { get; }   // for the "call Apply…" message
    internal abstract string OrdinalCollation { get; }  // "C" | "Latin1_General_100_BIN2" | "BINARY"
    internal virtual int? MaxKeyLength => null;         // 450 on SQL Server (see 4.3)

    // Model: called by the core model builder for each table, after the shared configuration.
    internal virtual void ConfigureStoreGrants(EntityTypeBuilder<StoreGrantEntity> b) { }
    internal virtual void ConfigureManualGrants(EntityTypeBuilder<ManualGrantEntity> b) { }
    internal virtual void ConfigureCatalog(EntityTypeBuilder<CatalogEntity> b) { }
    internal abstract bool IsModelFor(IModel model);    // the model was built by this dialect's Apply method

    // SQL: built once for each model from the table metadata (quoted names, columns in order).
    internal abstract EntitlementsStatements BuildStatements(EntitlementsTables tables, ISqlGenerationHelper sql);

    // Execution hooks with a default body; a dialect overrides only what differs.
    internal virtual Task<bool?> UpsertStoreGrantAsync(DbContext context, EntitlementsStatements s, DbParameter[] p, CancellationToken ct);
    internal virtual Task DeleteSubjectAsync(DbContext context, EntitlementsStatements s, DbParameter[] p, CancellationToken ct);
    internal virtual Task<IReadOnlyList<ObservedProductRow>> ReadObservedProductsAsync(DbContext context, EntitlementsStatements s, int limit, CancellationToken ct);
}
```

`EntitlementsStatements` holds the SQL text of: upsert store grant, insert manual grant, insert
catalog, delete subject (one or more statements), observed products, and a builder for the
"store grants with one of the products" query. `EntitlementsTables` is the current private
`TableSql` data, moved to `internal`.

How the provider packages plug in:

1. The core store classes become `public abstract` with a `private protected` constructor
   `(DbContext context, EntitlementsDialect dialect)`. Only the core and its friend assemblies can
   make a subclass.
2. Each provider package has `public sealed` subclasses with the public constructor of today, for
   example `PostgreSqlEntitlementStore(DbContext context)`. The constructor gives its dialect
   singleton to the base.
3. The base constructor checks, in this order: the provider name of the context, the
   entitlements tables in the model, and `dialect.IsModelFor(model)`. A failure throws
   `StoreConfigurationException` with the method to call. `IsModelFor` reads a setting that only
   that dialect applies (PostgreSQL: no column collation; SQL Server: `Latin1_General_100_BIN2` on
   `subject_id`; SQLite: provider type `long` on `observed_at`). Thus the model needs no marker
   annotation, and the PostgreSQL migration snapshot does not change.
4. Version check: the four packages ship together with one version. A provider assembly compares
   its own assembly version with the core assembly version in its constructor, before it touches
   an internal member. A difference throws `StoreConfigurationException` ("install the same
   version of all StoreBilling.Entitlements.EntityFrameworkCore packages"). This stops a
   `MissingMethodException` at run time after a partial update.

Why not the alternatives:

- Public abstract dialect: it makes the SQL builder types (`EntitlementsTables`, statements,
  execution hooks) a public contract. We cannot change them later without a break. A fourth
  provider from outside the repository can open an issue; we can make the seam public then.
- Internal interface: the seam needs default bodies for the execution hooks and the model hooks.
  An abstract class gives them without default interface members on internal types.
- Look-up by provider name in a static registry: the provider package registers itself when its
  assembly loads. This is implicit and fails late.

### 3. Model

The core keeps one internal model method:
`EntitlementsModel.Apply(ModelBuilder, string? schema, string tablePrefix, EntitlementsDialect dialect)`.
It applies the configuration of today, then calls the dialect hooks.

| Setting | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|
| `items`, `definition` | `HasColumnType("text")` (as today) | no column type: `nvarchar(max)` (`text` is the old non-Unicode LOB type) | `TEXT` (as today) |
| Indexed string columns (`store`, `store_key`, `subject_type`, `subject_id`) | `text` | `nvarchar(450)` (the EF Core SQL Server default for a string in a key or an index) | `TEXT` |
| All string columns | default collation | `UseCollation("Latin1_General_100_BIN2")`: ordinal and case-sensitive, as in PostgreSQL | `BINARY` (the SQLite default) |
| Time columns | `timestamptz`, converter `ToUniversalTime()` (as today) | `datetimeoffset(6)` (`HasPrecision(6)`), converter: UTC, cut to microseconds | `INTEGER`, converter: UTC microseconds since the Unix epoch (see 4.4) |
| Filtered index `WHERE "superseded_by" IS NULL` | as today | the same text (SqlClient sets `QUOTED_IDENTIFIER ON`) | the same text |
| Schema | parameter `schema` | parameter `schema` | no parameter (SQLite has no schemas) |

The PostgreSQL model is the same as in 0.3.0, call for call. A test compares the full relational
model (tables, columns, store types, nullability, indexes, filters) with the 0.3.0 shape, so
`dotnet ef migrations add` after the update gives an empty migration.

The microsecond cut on SQL Server and SQLite gives the same precision as PostgreSQL. The
compare-and-set on `observed_at` then gives the same result on the three databases. The
PostgreSQL converter does not change: the database cuts to microseconds already.

### 4. Every provider-specific statement and its equivalents

The PostgreSQL column is the SQL of 0.3.0. It moves to `PostgreSqlDialect` without a change.
A "golden SQL" test keeps the four PostgreSQL statements as string literals from 0.3.0 and
compares them with the built SQL of the test model.

#### 4.1 `Internal/EntitlementsSql.cs`

| # | Purpose | PostgreSQL (unchanged) | SQL Server | SQLite |
|---|---|---|---|---|
| S1 | Provider check | `ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL"` | `"Microsoft.EntityFrameworkCore.SqlServer"` | `"Microsoft.EntityFrameworkCore.Sqlite"` |
| S2 | Upsert store grant (compare-and-set) | `INSERT … AS g … ON CONFLICT (store, store_key) DO UPDATE SET … WHERE same subject AND g.observed_at < EXCLUDED.observed_at RETURNING (g.xmax = 0)` | Batch, see 4.2. Result in an `OUTPUT` parameter | `INSERT … AS g … ON CONFLICT (store, store_key) DO UPDATE SET … WHERE same subject AND g.observed_at < excluded.observed_at RETURNING ("id" = {id})`: the `id` is not in the `SET` list, so a new `id` means an insert |
| S3 | Insert manual grant, ignore a duplicate | `INSERT … ON CONFLICT (id) DO NOTHING` | `INSERT INTO m (…) SELECT {0}, … WHERE NOT EXISTS (SELECT 1 FROM m WITH (UPDLOCK, HOLDLOCK) WHERE id = {0})` | as PostgreSQL |
| S4 | Catalog seed | `INSERT … ON CONFLICT (id) DO NOTHING` | as S3 | as PostgreSQL |
| S5 | Delete a subject from both tables, atomic | `WITH m AS (DELETE FROM manual …) DELETE FROM grants …` | One batch with its own transaction only when `@@TRANCOUNT = 0`, see 4.2 | Two `DELETE` statements. The store opens an EF transaction only when the context has none (see 4.4) |
| S6 | Observed products | `CROSS JOIN LATERAL jsonb_array_elements(items::jsonb) AS i(item)`, `i.item ->> 'productId'`, `ORDER BY max(observed_at) DESC, keys COLLATE "C" NULLS FIRST LIMIT {0}` | `CROSS APPLY OPENJSON(g.items) WITH (productId nvarchar(max) '$.productId', planId …, offerId …) AS i`; `GROUP BY` and `ORDER BY` on `expr COLLATE Latin1_General_100_BIN2` (a `NULL` comes first in an ascending order by default); `OFFSET 0 ROWS FETCH NEXT {0} ROWS ONLY` | `FROM grants AS g, json_each(g.items) AS i`, `json_extract(i.value, '$.productId')`; `COLLATE BINARY NULLS FIRST LIMIT {0}`; `max(observed_at)` is an `INTEGER`, which the SQLite hook converts |
| S7 | Store grants with one of the products (composable `FromSqlRaw`) | `SELECT * FROM grants AS g WHERE EXISTS (SELECT 1 FROM jsonb_array_elements(…) AS i(item) WHERE …)` | The same `EXISTS` with `OPENJSON … WITH`; each JSON value compared with `COLLATE Latin1_General_100_BIN2`, because OPENJSON columns get the database collation (often case-insensitive) | The same `EXISTS` with `json_each` and `json_extract` |

#### 4.2 SQL Server details

The upsert (S2) is one batch. It runs in `sp_executesql`, so `SET NOCOUNT ON` stops at its end:

```sql
SET NOCOUNT ON;
DECLARE @try int = 0;
SET @written = NULL;                       -- OUTPUT parameter: 1 inserted, 0 updated, NULL nothing written
WHILE @written IS NULL AND @try < 2
BEGIN
    SET @try += 1;
    INSERT INTO grants (<columns>) SELECT <params>
    WHERE NOT EXISTS (SELECT 1 FROM grants WITH (UPDLOCK, HOLDLOCK) WHERE store = @s AND store_key = @k);
    IF @@ROWCOUNT = 1 SET @written = 1;
    ELSE
    BEGIN
        UPDATE grants SET <columns other than id, store, store_key, subject, superseded_by>
        WHERE store = @s AND store_key = @k AND subject_type = @t AND subject_id = @i AND observed_at < @o;
        IF @@ROWCOUNT = 1 SET @written = 0;
        ELSE IF EXISTS (SELECT 1 FROM grants WITH (UPDLOCK, HOLDLOCK) WHERE store = @s AND store_key = @k) BREAK;
    END
END
```

- The insert is atomic with its `NOT EXISTS` check: `UPDLOCK, HOLDLOCK` locks the key range. A
  parallel first insert waits, then sees the row and goes to the conditional update. No insert
  fails on the unique index, so no error goes into the host's transaction.
- The update is a single-statement compare-and-set, as on PostgreSQL. `UPDATE` reads its target
  rows with update locks also under `READ_COMMITTED_SNAPSHOT` (the Azure SQL Database default).
- The loop covers one more race: a subject deletion removes the row between the two statements.
  PostgreSQL then inserts, and the second pass does the same.
- No `MERGE`: `MERGE` needs `HOLDLOCK` for the same guarantee, and it has known defects with
  filtered indexes. The store grants table has a filtered index.

The subject deletion (S5) is one batch:

```sql
DECLARE @own bit = CASE WHEN @@TRANCOUNT = 0 THEN 1 ELSE 0 END;
BEGIN TRY
    IF @own = 1 BEGIN TRANSACTION;
    DELETE FROM manual WHERE subject_type = {0} AND subject_id = {1};
    DELETE FROM grants WHERE subject_type = {0} AND subject_id = {1};
    IF @own = 1 COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @own = 1 AND XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH
```

Inside a host transaction (`Database.CurrentTransaction` or an ambient `TransactionScope`),
`@@TRANCOUNT` is 1 or more, and the host commits or rolls back. The batch is one round trip, so it
also works with `EnableRetryOnFailure`, which rejects a transaction that the store opens itself.

The catalog save, supersede and revoke stay LINQ `ExecuteUpdate` with a condition. They need no
lock hint: the second of two parallel `UPDATE`s waits for the row lock and then reads the new row,
so its version check fails. The contract test with parallel saves pins this.

#### 4.3 SQL Server key length

The indexed string columns are `nvarchar(450)`. A longer value fails in SQL Server with error
2628. The SQL Server store checks the length of `store_key`, `subject_type` and `subject_id`
before the statement, and throws `ArgumentException` for a longer value. This gives a clear error and no database round trip.
PostgreSQL and SQLite have no limit. Store keys of the three stores are much shorter (see Q6).

#### 4.4 SQLite details

- Locks: SQLite has one write lock for each database file, not row locks. Each statement is
  atomic. A second writer waits until `DefaultTimeout` of the connection (30 s), then fails with
  `SQLITE_BUSY`. Microsoft.Data.Sqlite starts a host transaction with `BEGIN IMMEDIATE`, so host
  transactions wait for each other at their start (step 2 checks this).
- Atomic writes: S2, S3, S4 and the conditional `UPDATE`s are one statement each, so they are
  atomic. S5 is two statements: when `Database.CurrentTransaction` and `Transaction.Current` are
  both `null`, the store runs them in its own EF transaction, inside
  `Database.CreateExecutionStrategy().ExecuteAsync`. Otherwise they join the host transaction.
- Times: EF Core cannot compare or order `DateTimeOffset` on SQLite (it is stored as `TEXT`). The
  SQLite model stores each time column as `INTEGER`: UTC microseconds since the Unix epoch, with a
  value converter. Thus SQLite compares and orders numbers. The places that compare or order times:
  - `GrantsAccess`: `expires_at > now`, `grace_period_ends_at > now`;
  - `ListActiveGrantsAsync` manual grants: `starts_at <= now`, `ends_at > now`;
  - `ListStoreGrantsAsync`: order by `observed_at`;
  - `ListStoreGrantsToRefreshAsync`: `expires_at < x`, `observed_at < y`, order by `observed_at`;
  - `ListManualGrantsAsync`: order by `granted_at`;
  - `CountManualGrantSubjectsAsync`: `ends_at > now`;
  - S2: `observed_at < excluded.observed_at`; S6: `max(observed_at)` and the order by it.

  The LINQ parameters and the raw SQL parameters both use the column type mapping, so they get the
  same converter. The times in the line item JSON stay ISO-8601 text; no query compares them.
- Versions: `RETURNING` needs SQLite 3.35 or later; JSON functions need 3.38, or an older build with
  JSON1. The SQLite bundle of `Microsoft.EntityFrameworkCore.Sqlite` 8 and 10 is newer.
- Ordinal order: `BINARY` compares UTF-8 bytes, which is the same order as PostgreSQL `"C"`.

#### 4.5 `EntityFrameworkEntitlementStore.cs`

| Place | Today | Change |
|---|---|---|
| Constructor | `EntitlementsSql.For(context)` with the PostgreSQL check | `private protected` constructor with the dialect; checks of section 2 |
| `UpsertStoreGrantAsync` | `SqlQueryRaw<bool>(UpsertStoreGrant)` | `dialect.UpsertStoreGrantAsync` (default: the same `SqlQueryRaw<bool>`; SQL Server: `ExecuteSqlRaw` with an `OUTPUT` parameter); SQL Server key length check (4.3) |
| `ListStoreGrantsAsync`, `ListStoreGrantsToRefreshAsync` | `EF.Functions.Collate(g.StoreKey, "C")` | `EF.Functions.Collate(g.StoreKey, dialect.OrdinalCollation)` (the parameter is `[NotParameterized]`, so the value goes into the SQL as a constant) |
| `AddManualGrantAsync` | `ExecuteSqlRaw(InsertManualGrant)`, 0 rows = duplicate | no change (S3 SQL from the dialect) |
| `ListObservedProductsAsync` | `SqlQueryRaw<ObservedProductRow>` | `dialect.ReadObservedProductsAsync` (SQLite reads `long`) |
| `CountStoreGrantSubjectsAsync` | `FromSqlRaw(StoreGrantsWithProducts)` | no change (S7 SQL from the dialect) |
| `DeleteSubjectAsync` | `ExecuteSqlRaw(DeleteSubject)` | `dialect.DeleteSubjectAsync` |
| Other LINQ (find, active grants, revoke, supersede, counts) | provider-neutral | no change |

#### 4.6 `EntityFrameworkEntitlementCatalogStore.cs`

| Place | Today | Change |
|---|---|---|
| Constructor | `EntitlementsSql.For(context)` | `private protected` constructor with the dialect |
| Seed | `INSERT … ON CONFLICT (id) DO NOTHING` | S4 from the dialect |
| Save | LINQ `ExecuteUpdate … WHERE version = expected` | no change |
| Log category of event 6011 | `EntityFrameworkEntitlementCatalogStore` | no change: the DI helper keeps `CreateLogger<EntityFrameworkEntitlementCatalogStore>()`, so the documented log filter still works |

#### 4.7 `Model/EntitlementsModelBuilderExtensions.cs`

The public class moves out of the core (see section 5). The configuration code goes into the
internal `EntitlementsModel.Apply` with the dialect hooks of section 3. The comment "Npgsql writes
only UTC to timestamptz" moves to the PostgreSQL dialect.

### 5. Public API

Core (`PublicAPI.Unshipped.txt`, `*REMOVED*` lines for shipped members):

```text
*REMOVED*StoreBilling.Entitlements.EntityFrameworkCore.EntitlementsModelBuilderExtensions
*REMOVED*static ...EntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlements(this ModelBuilder! modelBuilder, string? schema = null, string! tablePrefix = "") -> ModelBuilder!
*REMOVED*...EntityFrameworkEntitlementStore.EntityFrameworkEntitlementStore(DbContext! context) -> void
*REMOVED*...EntityFrameworkEntitlementCatalogStore.EntityFrameworkEntitlementCatalogStore(DbContext! context, EntitlementCatalog? seed = null, EntitlementCatalogCache? cache = null, ILogger? logger = null) -> void
*REMOVED*StoreBilling.Entitlements.EntityFrameworkCore.EntityFrameworkEntitlementsBuilderExtensions
*REMOVED*static ...EntityFrameworkEntitlementsBuilderExtensions.UseEntityFrameworkCoreStore<TContext>(this EntitlementsBuilder! builder, bool seedCatalogIfEmpty = true) -> EntitlementsBuilder!
```

The two store types stay, with all their methods, but they become `abstract` (the analyzer gives
the exact lines). Code that types a field or a parameter as `EntityFrameworkEntitlementStore`
compiles without a change. Package validation against 0.3.0 reports these breaks; a
`CompatibilitySuppressions.xml` in the core lists each one (generated, then read line by line).

Each provider package (`PublicAPI.Unshipped.txt`, all new; namespace
`StoreBilling.Entitlements.EntityFrameworkCore`, so the `using` of today stays valid):

```csharp
// PostgreSql
public static class PostgreSqlEntitlementsModelBuilderExtensions
{   ModelBuilder ApplyStoreBillingEntitlementsForPostgreSql(this ModelBuilder modelBuilder, string? schema = null, string tablePrefix = ""); }
public sealed class PostgreSqlEntitlementStore : EntityFrameworkEntitlementStore
{   PostgreSqlEntitlementStore(DbContext context); }
public sealed class PostgreSqlEntitlementCatalogStore : EntityFrameworkEntitlementCatalogStore
{   PostgreSqlEntitlementCatalogStore(DbContext context, EntitlementCatalog? seed = null, EntitlementCatalogCache? cache = null, ILogger? logger = null); }
public static class PostgreSqlEntitlementsBuilderExtensions
{   EntitlementsBuilder UsePostgreSqlStore<TContext>(this EntitlementsBuilder builder, bool seedCatalogIfEmpty = true) where TContext : DbContext; }

// SqlServer: the same four types with "SqlServer" (ApplyStoreBillingEntitlementsForSqlServer, UseSqlServerStore<TContext>).
// Sqlite:    the same four types with "Sqlite"; ApplyStoreBillingEntitlementsForSqlite(this ModelBuilder, string tablePrefix = "") has no schema.
```

The DI methods keep the registrations of today: `IEntitlementStore`, `IEntitlementAdminQueries`
(the registered store), `EntityFrameworkEntitlementCatalogStore` (the base type, so a host that
resolves it still works), `IEntitlementCatalogStore` and `IEntitlementCatalogProvider`, all scoped.
One internal core helper does it for the three packages.

### 6. Breaking change and migration (0.3.x → 1.0.0)

This is a break for every user of `StoreBilling.Entitlements.EntityFrameworkCore`. The library is
0.x, so it first went into the next minor, 0.4.0. The release became 1.0.0, the first stable version. The CHANGELOG ("Changed", marked as breaking) and the
README give these steps for a PostgreSQL host:

1. Add the package `StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql` (the same version as
   the core).
2. Change `modelBuilder.ApplyStoreBillingEntitlements(…)` to
   `modelBuilder.ApplyStoreBillingEntitlementsForPostgreSql(…)`. The arguments do not change.
3. Change `UseEntityFrameworkCoreStore<TContext>()` to `UsePostgreSqlStore<TContext>()`.
4. If you make the stores yourself, change `new EntityFrameworkEntitlementStore(context)` to
   `new PostgreSqlEntitlementStore(context)`, and the catalog store the same way.
5. Run `dotnet ef migrations add`. The migration must be empty: the tables, the columns and the
   SQL do not change.

There is no data migration. The other packages of the repository do not change.

### 7. Package metadata and build

- New `src/StoreBilling.Entitlements.EntityFrameworkCore.{PostgreSql,SqlServer,Sqlite}/` with a
  csproj (a `ProjectReference` to the core only), `PublicAPI.Shipped.txt` (empty, `#nullable
  enable`), `PublicAPI.Unshipped.txt`. Description: for example "SQL Server 2019+ and Azure SQL
  Database storage for StoreBilling.Entitlements through Entity Framework Core …". Tags:
  `$(PackageTags);entitlements;entity-framework-core;<postgresql|sqlserver|azure-sql|sqlite>`.
- Core csproj: description becomes provider-neutral; the `postgresql` tag goes to the new package;
  `InternalsVisibleTo` for the three provider assemblies.
- `Directory.Build.props`: the three new packages have no package validation baseline (their
  first release). Change the baseline condition so that it does not apply to them; the comment
  there already says that a package gets a baseline from the release after its first one.
- `StoreBilling.slnx`: the new source and test projects.
- `.github/dependabot.yml`: ignore the major updates of `Microsoft.EntityFrameworkCore.SqlServer`
  and `.Sqlite` (already in the `Microsoft.EntityFrameworkCore*` pattern) and keep the Npgsql rule.
- `release.yml`: the comment with the list of packed packages.

### 8. Tests

**Layout.** The current test project becomes the PostgreSQL project (`git mv`, so the history
stays). The tests that are not provider-specific move into shared source files. Each provider
project compiles them with `<Compile Include … Link=…>`, as the contract suites are shared today.

```text
tests/StoreBilling.Entitlements.EntityFrameworkCore.Shared/      source files only, no csproj
  IEntitlementsDatabase.cs     fixture contract: create a database, the store factories, the DI method, capabilities
  TestDbContext.cs             host contexts; OnModelCreating calls TestProvider.ApplyEntitlements (a partial class in each project)
  PerCallStores.cs             moved from today
  StoreSuite.cs                today's EntityFrameworkEntitlementStoreTests, provider-neutral part
  CatalogStoreSuite.cs         today's catalog store tests
  DependencyInjectionSuite.cs  today's DI tests
  ContractSuites.cs            the three contract test classes (store, catalog, linked grant)
  ModelSuite.cs                tables, columns, indexes; expected store types from the fixture
tests/StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql.Tests/  Testcontainers postgres:17-alpine (today)
tests/StoreBilling.Entitlements.EntityFrameworkCore.SqlServer.Tests/   Testcontainers mcr.microsoft.com/mssql/server:2019-latest
tests/StoreBilling.Entitlements.EntityFrameworkCore.Sqlite.Tests/      in-process SQLite, no container
```

Each provider project has a fixture, one `[Collection]` class for each shared suite (for example
`public class SqlServerStoreTests(SqlServerFixture db) : StoreSuite(db)`), and its own tests.
Both target frameworks run each project, with the provider packages of the matching EF Core major.

**Fixtures.**

- PostgreSQL: no change (one container, one new database for each test, pooling off).
- SQL Server: one container, one new database for each test, `READ_COMMITTED_SNAPSHOT ON` (the
  Azure SQL Database default). The race tests also run on one database with it `OFF`. The image
  name can be changed with the environment variable `STOREBILLING_TEST_MSSQL_IMAGE`, because the
  2019 image is `linux/amd64` only (see Q7).
- SQLite: one new database file in a temporary folder for each test, WAL mode, deleted at the
  end. No `:memory:` database: the per-call stores and the parallel tests need many connections,
  and a shared-cache memory database uses table locks, which a host on a file does not get.

**Capabilities.** The fixture tells the suite what the database can do. The only one now:
`ParallelWriteTransactions` (true for PostgreSQL and SQL Server, false for SQLite).
`An_insert_race_inside_a_host_transaction_does_not_abort_it` needs it. SQLite gets its own test
for the same rule: a second host transaction waits for the first, and then its upsert is correct.

**PostgreSQL stays the same.** All tests of today run on PostgreSQL with the same assertions. A
PostgreSQL-only test moves the 0.3.0 statements in as literals (golden SQL) and a full-model shape
test (section 3).

**New tests, all providers** (tests first):

- T1 Upsert results: insert, update, stale, bound to another subject, also when the times have
  ticks below one microsecond (they are cut the same way).
- T2 50 parallel first inserts of one key: one `Inserted`, 49 `Stale`, one row, no error.
- T3 A subject deletion between two parallel upserts (the retry pass of 4.2): the row exists at
  the end.
- T4 Case and order: `"Alice"` and `"alice"` are two subjects; two store keys that differ only in
  case are two rows; `ListStoreGrantsAsync` orders keys ordinal; observed products group `"Premium"`
  and `"premium"` apart.
- T5 Observed products and counts with JSON values that have quotes, Unicode and a missing plan.
- T6 Delete subject: atomic outside a host transaction; joins a host transaction and rolls back
  with it.
- T7 Wrong setup: the provider of another package (for example `SqlServerEntitlementStore` on a
  SQLite context), and a model from another dialect's `Apply` method, throw
  `StoreConfigurationException` with the correct method name.
- T8 Host migration pipeline (the test of today) on each provider: the model gives valid DDL,
  including the filtered index.

**Provider-specific tests.**

- SQL Server: `nvarchar(450)` and `Latin1_General_100_BIN2` in the model; a 451-character subject ID
  throws `ArgumentException` before SQL; a host transaction with `EnableRetryOnFailure` and a
  subject deletion; the trailing-space rule (a test pins the documented difference, Q8).
- SQLite: time columns are `INTEGER`; a time before 1970 and one after 9000 compare correctly;
  `ApplyStoreBillingEntitlementsForSqlite` has no schema; a writer that waits longer than the
  timeout gets `SqliteException` with `SQLITE_BUSY` (documented behaviour).
- Version guard: a unit test of the version comparison (no database).

### 9. CI

- `ci.yml` `test` job: no new service. Testcontainers starts the SQL Server container on
  `ubuntu-latest` (Docker with Linux containers is there). The image is about 1.5 GB, so the job
  takes longer; the first PR run measures it.
- `cross-platform.yml` and `release.yml`: the filter skips the PostgreSQL and SQL Server test
  projects on Windows and macOS. The SQLite project runs on all three systems, so the EF Core store
  gets a test on Windows and macOS for the first time.
- No change to `lint`, `content-check` or `security`. The new test packages
  (`Microsoft.EntityFrameworkCore.SqlServer`, `.Sqlite`, `Testcontainers.MsSql`) go through
  NuGetAudit; the tests use the newest patch of each major (the 8.0.0 SqlServer provider brings a
  vulnerable `Microsoft.Data.SqlClient`).

### 10. Documentation

- ADR-0009 (new, in this PR as PROPOSED, ACCEPTED at merge): provider packages and the internal
  dialect. ADR-0007 gets "Amended by ADR-0009" (the "PostgreSQL only" point). ADR-0003 gets an
  amendment for the three packages (no new third-party dependency).
- `README.md`: the package table and the install lines; the section "PostgreSQL store (EF Core)"
  becomes "EF Core stores" with one sample for each provider, the table of differences (section
  11) and the migration steps of section 6.
- `docs/guides/host-integration.md`: the store sample and the log filter text.
- `docs/architecture.md`: the package diagram and the section "EF Core store".
- `AGENTS.md`: the layout lists (source and test projects), and the CI note about Docker.
- `CHANGELOG.md` `[Unreleased]`: Added (three packages), Changed (breaking: core API and steps),
  and the behaviour differences.

### 11. Behaviour differences (README and XML docs)

The public behaviour is the same on the three databases, with these exceptions:

| Topic | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|
| Key length (`store_key`, `subject_type`, `subject_id`) | no limit | 450 characters; a longer value throws `ArgumentException` | no limit |
| Trailing spaces in keys | significant | not significant: `"a"` and `"a "` are the same key (SQL Server comparison rule) | significant |
| Parallel writers | row locks | row and key-range locks | one writer for each database file; other writers wait up to the command timeout, then fail with `SQLITE_BUSY` |
| Host transactions | in parallel | in parallel | one at a time (`BEGIN IMMEDIATE`) |
| Several processes | yes | yes | on a local file system only (not a network share); WAL mode recommended; not for several servers |
| Schema | yes | yes | no |
| Time storage | `timestamptz` (µs) | `datetimeoffset(6)` (µs, offset 0) | `INTEGER`, µs since the Unix epoch; your own raw SQL must convert it |
| Minimum version | PostgreSQL that the Npgsql provider supports | SQL Server 2019, Azure SQL Database (compatibility level 130 or higher for `OPENJSON`) | SQLite 3.38 (the bundled library of EF Core 8 and 10 is newer) |

### 12. Files

- `src/StoreBilling.Entitlements.EntityFrameworkCore/` — changed: `Internal/EntitlementsSql.cs`
  (provider-neutral, uses the dialect), `Internal/EntitlementsDialect.cs`,
  `Internal/EntitlementsStatements.cs`, `Internal/EntitlementsModel.cs` (new),
  `EntityFrameworkEntitlementStore.cs`, `EntityFrameworkEntitlementCatalogStore.cs` (abstract),
  `Model/EntitlementsModelBuilderExtensions.cs` and
  `DependencyInjection/EntityFrameworkEntitlementsBuilderExtensions.cs` (removed; internal helper
  instead), csproj, `PublicAPI.Unshipped.txt`, `CompatibilitySuppressions.xml` (new).
- `src/StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql/`, `.SqlServer/`, `.Sqlite/` — new:
  `<Provider>Dialect.cs` (internal), store classes, model and DI extensions, csproj, PublicAPI files.
- `tests/…` — section 8.
- `Directory.Build.props`, `StoreBilling.slnx`, `.github/workflows/*.yml`, `.github/dependabot.yml`.
- Docs of section 10.

### 13. Risks and open questions (default in bold)

- Q1. Seam: **internal abstract class + `InternalsVisibleTo` + version check** — or a public
  abstract dialect that other people can implement (a larger public contract).
- Q2. Model method names: **`ApplyStoreBillingEntitlementsFor<Provider>`** — or the old name
  `ApplyStoreBillingEntitlements` in the PostgreSQL package (no source change for PostgreSQL
  hosts, but an ambiguous call when a host references two provider packages).
- Q3. Provider dependency: **the provider packages reference only the core; the host brings
  the EF Core provider** — or each package also references its provider (a version floor, but a
  conflict risk, for example with a SQLCipher host on SQLite).
- Q4. Removed members: **remove them** (a compile error) — or keep them one minor as
  `[Obsolete(…, error: true)]` with the migration text in the message.
- Q5. SQLite time storage: **`INTEGER`, UTC microseconds since the Unix epoch** — or ISO-8601 UTC
  text with a fixed format (easy to read; also sorts correctly).
- Q6. SQL Server key length: **450 characters with an `ArgumentException`** — or a longer
  `store_key` (up to 850 characters fits the 1700-byte index key with `store`). App Store, Google
  Play and Stripe keys of today are shorter than 450.
- Q7. The `mssql/server:2019-latest` image is `linux/amd64` only. CI has no problem. On an
  arm64 computer it needs emulation and it can fail to start. **Keep 2019 in CI; let a developer
  set `STOREBILLING_TEST_MSSQL_IMAGE` (for example to a 2022 image).**
- Q8. SQL Server trailing spaces: **document the difference** — or add a `DATALENGTH` check in
  the raw SQL (LINQ queries cannot get it, so the rule is not the same in all places).
- Risk: the SQL Server upsert is two statements in one batch, not one statement. Section 4.2 shows
  why each order of events gives the PostgreSQL result; T2 and T3 test it.
- Risk: SQL Server error 2628 or `SQLITE_BUSY` inside a host transaction. SQL Server keeps the
  transaction open (no `XACT_ABORT`); the host decides. The store does not catch database errors.

## Deviations from the plan

- SQL Server writes (4.2): no `UPDLOCK, HOLDLOCK`. A test showed that, inside host transactions,
  the key-range lock made a write of one new grant wait for the commit of another host transaction
  that wrote a different new grant. The batches now run the `INSERT` in `TRY` and catch a duplicate
  key (2601, 2627); then the conditional `UPDATE` runs. Only the written rows are locked, as on
  PostgreSQL. `SET XACT_ABORT OFF` (for the batch only) keeps the host's transaction usable after the
  caught duplicate, also when the host connection has `XACT_ABORT ON` (tested). The manual grant and
  catalog inserts use the same pattern.
- SQL Server deadlocks: a test with parallel upserts and subject deletions of one subject gave error
  1205, because a deletion locked the subject index before the unique key and a write did the
  reverse. The deletion now reads the keys of the subject, then deletes through the unique key
  (`FORCESEEK`), in the lock order of the writes. As a second guard, the upsert and delete batches
  run again after a 1205 when the host has no transaction (at most 5 times). Inside a host
  transaction, SQL Server has rolled back the host's transaction, so the error goes to the host.
  Correction after the merge: CI on real hardware still gave 1205 (62 times in 50 local rounds of
  the scenario). The deadlock graph showed the true cause: an insert writes the subject index
  before the unique index, and the deletion seeks the subject index (the subject is in its
  predicate), so it locked the new entry of a parallel insert. The deletion, the conditional update
  and its existence check now use `FORCESEEK` on the unique index. A SQL Server test runs the
  scenario 30 times and checks that the deadlock counter of the server does not move.
  With `READ_COMMITTED_SNAPSHOT OFF` (the SQL Server default) a second pair deadlocked: the read
  after an upsert that wrote nothing (S on the unique index entry, then S on the row) and the
  deletion (X on the row, then U to X on the entry). The deletion now takes `XLOCK` on the entry at
  once. The test runs with the setting on and off.
  Two host transactions that write the same two grants in opposite order still deadlock, on SQL
  Server and on PostgreSQL alike (measured: 10 of 10 on SQL Server); the README says so.
- SQL Server key lengths (review item 1, Q6 changed): store 32, store key 800, subject type 64,
  subject ID 768 characters, so each index key is 1700 bytes or less. A model test pins the limits.
- Version check (review item 2): no run-time check. Each provider package depends on the core with
  an exact version (`[x.y.z]`, `ExactProjectReferenceVersions` in `Directory.Build.targets`). A
  run-time check in the provider constructor cannot run before the JIT resolves the internal members.
- Trailing spaces (review item 5, Q8 changed): rejected with `ArgumentException` on every database,
  for writes and reads, not only documented.
- Model check (section 2): the read-optimized EF model keeps no collations, so `IsModelFor` reads
  the type mappings: PostgreSQL = no size on `subject_id` and a `DateTimeOffset` provider type;
  SQL Server = size 768 on `subject_id`; SQLite = a `long` provider type on `observed_at`.
- PostgreSQL proof: `GoldenSqlTests` compares the sent commands with the 0.3.0 text, and
  `ModelTests` compares `GenerateCreateScript()` with the script of 0.3.0 (taken from `main`), on
  net8.0 and net10.0.
- The SQL Server tests also cover a retry execution strategy (`EnableRetryOnFailure`) and a
  database with `READ_COMMITTED_SNAPSHOT OFF`. The SQLite tests confirm `BEGIN IMMEDIATE` (a second
  host transaction waits) and `SQLITE_BUSY` after the timeout.
