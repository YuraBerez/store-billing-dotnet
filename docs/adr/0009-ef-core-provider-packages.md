# ADR-0009: EF Core store in provider packages with an internal SQL dialect

Status: PROPOSED
Date: 2026-12-10

## Context

`StoreBilling.Entitlements.EntityFrameworkCore` works only with PostgreSQL (ADR-0007). The stores
check the provider name, and the writes use PostgreSQL SQL (`ON CONFLICT`, `RETURNING xmax`,
`jsonb_array_elements`, a writable CTE). A host on SQL Server, Azure SQL Database or SQLite must
write its own `IEntitlementStore`, with the difficult compare-and-set (#66).

The model also differs for each database. SQL Server needs a binary collation, so that keys are
case-sensitive, and it cannot use the old `text` type for JSON. SQLite cannot compare
`DateTimeOffset` values in SQL.

## Options

1. One package with all dialects and a check of the provider name. Each host gets the code of
   all databases, and the core knows every provider.
2. A provider-neutral core and one package for each database. The dialect is an internal type of
   the core, and the provider packages are friend assemblies.
3. As option 2, with a public dialect type that other people can implement.

## Decision

Option 2.

- `StoreBilling.Entitlements.EntityFrameworkCore` is the core: the entities, the model
  configuration, the two stores as public abstract classes, and the internal
  `EntitlementsDialect`. It references only `Microsoft.EntityFrameworkCore.Relational`.
- `StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql`, `.SqlServer` and `.Sqlite` each
  contain one dialect, a model method, the sealed store classes and a DI method. They reference
  only the core. The host brings the EF Core provider, as in ADR-0007.
- The PostgreSQL SQL and model do not change. A test keeps the 0.3.0 statements as literals.
- SQL Server: a binary collation on all string columns, `nvarchar(450)` index keys,
  `datetimeoffset(6)`, `OPENJSON`, and an insert-then-update batch with `UPDLOCK, HOLDLOCK`
  instead of `ON CONFLICT`.
- SQLite: `json_each`, `ON CONFLICT … RETURNING`, times as `INTEGER` microseconds, and one
  writer for each database file.
- All packages have the same version. A provider package checks the core version when a store is
  made.
- The core API break goes into 0.4.0, with migration steps in the CHANGELOG and the README.

Details: [plan](../plans/ef-core-providers.md).

## Consequences

- A PostgreSQL host adds one package and changes three names. Its schema does not change.
- The public behaviour is the same on the three databases, except the differences in the README
  table (key length and trailing spaces on SQL Server, the write lock on SQLite).
- A fourth database needs a change in this repository. If a request comes from outside, a public
  dialect (option 3) can come later.
- The SQLite tests need no container, so the EF Core store gets tests on Windows and macOS.

## Links

- Amends [ADR-0007](0007-ef-core-storage-in-host-dbcontext.md) (PostgreSQL only) and
  [ADR-0003](0003-dependency-policy.md) (packages of the entitlements layer).
- Plan: [ef-core-providers](../plans/ef-core-providers.md)
