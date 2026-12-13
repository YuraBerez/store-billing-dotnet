# ADR-0007: EF Core storage as a model in the host's DbContext

Status: ACCEPTED; amended by [ADR-0009](0009-ef-core-provider-packages.md) (provider packages: PostgreSQL, SQL Server, SQLite) and [ADR-0010](0010-subscription-event-history.md) (event history tables)
Date: 2026-12-04

## Context

`StoreBilling.Entitlements` keeps state only through `IEntitlementStore` and
`IEntitlementCatalogStore` (ADR-0006). The in-memory stores are for tests and one instance. A
production host needs a database store. The difficult part of a store is the atomic
compare-and-set on the newest `ObservedAt`: if each host writes it, it is written many times, and
a mistake there gives or keeps access that the store removed.

Hosts also need these rows in their own transactions. An admin tool must commit a manual grant
together with its audit entry, and a host must own its schema and its migrations.

## Options

1. Own `DbContext` and shipped PostgreSQL migrations. The package owns the schema. The host
   cannot commit a grant and its own data in one transaction, and two migration histories
   must stay in step.
2. A model that the host applies to its own `DbContext`, as ASP.NET Core Identity does. The host
   owns the migrations, the schema and the transaction.
3. No EF package. Every host writes its own store.

## Decision

Option 2: the package `StoreBilling.Entitlements.EntityFrameworkCore`.

- `modelBuilder.ApplyStoreBillingEntitlements(schema, tablePrefix)` adds three tables to the
  host's model: `store_grants` (one row for each grant; line items in a `text` JSON column; unique
  `(store, store_key)`; indexes for the subject, the read path with
  `WHERE superseded_by IS NULL`, and the reconciliation job), `manual_grants` and `catalog` (one row:
  `id = 1`, `version`, `definition` as JSON). The package ships no migrations.
- The entity types are internal and the package adds no public `DbSet`. The host cannot load a
  row, change it and save it over a compare-and-set result. All access goes through
  `EntityFrameworkEntitlementStore` and `EntityFrameworkEntitlementCatalogStore`.
- **PostgreSQL only.** The writes use PostgreSQL SQL. The stores check
  `Database.ProviderName` when they are created and throw `StoreConfigurationException` for another
  provider. The package references only `Microsoft.EntityFrameworkCore.Relational`, with the
  lowest version of the lowest supported major that has no known vulnerability in its dependency
  graph (NuGetAudit): 8.0.10 for `net8.0` (8.0.0 to 8.0.8 bring a vulnerable
  `Microsoft.Extensions.Caching.Memory`), 10.0.0 for `net10.0`. This is a lower bound: a host on
  any later patch or major gets its own version from NuGet without a downgrade error (NU1605). Raise
  the bound only for a new advisory. The host brings `Npgsql.EntityFrameworkCore.PostgreSQL`.
  Dependabot ignores `Microsoft.EntityFrameworkCore.Relational` (amended 2026-12-10): a version
  update would raise the bound, and NuGetAudit already fails the build on a vulnerable version.
  8.0.9 is not on nuget.org, so 8.0.10 is the lowest for `net8.0`.
- **One statement for each write.** `UpsertStoreGrantAsync` is `INSERT … ON CONFLICT (store,
  store_key) DO UPDATE SET … WHERE` same subject `AND observed_at < EXCLUDED.observed_at
  RETURNING (xmax = 0)`. The subject, `superseded_by` and `id` are not in the `SET` list. When no
  row comes back, one read tells `BoundToOtherSubject` from `Stale`. Parallel first inserts do
  not fail on the unique index, so a race never aborts the host's transaction. Supersede, revoke
  and catalog save are conditional `UPDATE`s (`superseded_by IS NULL`, `revoked_at IS NULL`,
  `version = expected`). A manual grant and the catalog seed use `INSERT … ON CONFLICT DO
  NOTHING`. A subject deletion removes the rows of both tables in one statement.
- **SQL from the model.** Schema, table and column names come from the EF model and are quoted
  by the provider. Every value is a parameter made by the type mapping of its column.
- **Transaction.** The stores never call `SaveChanges`, so they never save the host's tracked
  changes. Every statement runs at once on the context's connection and joins
  `Database.CurrentTransaction` when there is one. Without a transaction, each statement commits
  alone, which is safe because each write is one statement.
- **Untracked reads.** Every read uses `AsNoTracking`, so a read after a write in the same
  context returns the new state.
- **UTC.** Every time is converted to UTC before it is written or used as a parameter, and a
  value converter on each time column does the same for EF queries. Reads give offset 0.
  PostgreSQL keeps microseconds, so the store does too.
- **Catalog.** The in-code catalog is the seed of an empty database only. When the stored
  catalog has other definitions, the first load logs Warning 6011. A save is accepted only with
  the stored version. Outside a host transaction it calls `EntitlementCatalogCache.Invalidate()`.
  Inside one it does not, because EF Core gives no commit hook to the store: a clear before the
  commit lets a reload cache the old catalog or one that a rollback removes. The host calls
  `Invalidate()` after its commit.

## Consequences

- The host adds a migration after it applies the model, and again when a later version of the
  package changes the model. The CHANGELOG states each model change.
- Another database needs its own `IEntitlementStore`. The store contract tests show the
  required behavior.
- The package is not AOT-compatible (EF Core). The JSON columns use a source-generated
  `System.Text.Json` context.
- The model uses internal entity types, so EF Core compiled models (`dbcontext optimize`) of the
  host do not compile with it.
- The tests run the shared store contract suites and the EF-only tests on PostgreSQL in a
  Testcontainers container. CI runs them on Linux; the Windows and macOS test runs skip them,
  because those runners have no Linux containers.

## Links

- Plan: [entitlements](../plans/entitlements.md), section 4
- [ADR-0003](0003-dependency-policy.md), [ADR-0006](0006-entitlements-optional-stateful-layer.md)
