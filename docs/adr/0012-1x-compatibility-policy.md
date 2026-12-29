# ADR-0012: Compatibility policy of 1.x

Status: PROPOSED
Date: 2026-12-29

## Context

ADR-0004 lets a minor version before 1.0 break the API. Since 1.0.0 a host can update a minor
or patch version with no source change in the normal case. A release can list host steps in its
CHANGELOG `### Upgrade notes`. Release 1.1.0 needed two: an additive migration (see "Storage
contracts") and a `BEGIN IMMEDIATE` transaction on SQLite. Release 1.2.0 added `Store.Paddle` to an
enum, so a host `switch` on `Store` without a `default` branch gets warning CS8509/CS8524, which
fails a build with warnings as errors. This ADR states what 1.x promises, so a reviewer can reject a
change that breaks the promise. ADR-0004 stays valid for the tracking tools. Its rule "a minor version
can break the API" ended at 1.0.0. A breaking change needs a new major version.

## Decision

SemVer applies. All packages ship at one version. A package that depends on another package of
this repository takes the same version.

### Public API

The public API is every public type and member in the `PublicAPI.Shipped.txt` file of each package.
The values of the `Store` and other enums are public too (see "Enums").

- A minor release only adds to the public API.
- A removed or renamed type or member is breaking.
- A changed signature is breaking. This includes a type, nullability, parameter order and default value.
- A new required parameter is breaking. Add an overload instead.
- A new abstract member on a public interface or abstract class that a host can implement is breaking.
- A changed behavior that the README, a guide or an ADR states is breaking.
- The text of an exception message, a log message and the log event IDs are not public API. A
  log event ID does not change after release, but a new ID can appear.
- Internal types are not public API.
- Package validation compares each package with the baseline version that `Directory.Build.props`
  sets in `PackageValidationBaselineVersion`, and fails the pack on a break. Until the in-flight
  change that moves the baseline to 1.2.0 lands (an open pull request does it), the baseline is
  1.0.0. From then on the release PR moves it to each new version, and a package that is new in a
  release gets its baseline in the next one.
  A `CompatibilitySuppressions.xml` entry is not allowed in 1.x for a change in this list.
- `PublicAPI.Unshipped.txt` content moves to `PublicAPI.Shipped.txt` at each release. An entry in
  `Shipped` is not removed or changed in 1.x.

### The entitlement store contract

`IEntitlementStore` is implemented by hosts. `IEntitlementService` is implemented by the package.

- A new member of `IEntitlementStore` has a default body that is correct with the current members,
  as `ApplyStoreGrantAsync` and `FindManualGrantAsync` do (ADR-0004). A default body has a test.
- A member that has no correct default body goes into a new optional interface, as
  `ISubscriptionEventQueries` does. A caller checks for it at run time.
- A member that the host must implement is added only in a new major version.
- A new member of `IEntitlementService` can be abstract in a minor release, because the package
  implements it. A host fake of the interface can break. The CHANGELOG entry says so under
  `### Changed`, and a narrow `CP0006` suppression is allowed for it (ADR-0004).
- The semantics of a member do not change. The compare-and-set of `UpsertStoreGrantAsync` and the
  result values of `StoreGrantWriteResult` are part of the contract.

### Wire contracts

- A parser of a store notification or a store API response ignores unknown JSON fields. The
  source-generated `System.Text.Json` contexts set no `JsonUnmappedMemberHandling.Disallow`, so the
  default of `System.Text.Json` (ignore) applies. A test of each parser should pin this.
- A new field that a store adds, or a new event type, never makes a parser throw. A new event type or
  status maps to `NotificationKind.Unknown` or `SubscriptionStatus.Unknown` and keeps the raw
  strings (`docs/architecture.md`).
- A minor release can map a store value that was `Unknown` to a more exact kind. This changes no
  signature, and the CHANGELOG entry names the mapping.
- A field that a parser requires and the store removes throws a `SignatureVerificationException` or
  `StoreApiException`, as before. The error types and their `Reason` values stay.
- The HTTP clients send only what the store documents. A change of the pinned API version of a store
  (for example `PaddleOptions.ApiVersion`) is a minor release only when the default stays valid for
  the old data.

### Storage contracts

These contracts are public API too.

- **EF Core schema.** A minor release only adds: a table, a nullable column, a column with a
  default value, or a non-unique index. A destructive change is never allowed in 1.x: a rename,
  a drop, a type change, a narrower column, a unique index on existing data, or a new column that
  the host must fill.
- **A minor release can require a host migration**, if the change only adds (the case of 1.1.0:
  two tables and five nullable columns). The packages ship no migrations (ADR-0007), so the
  host runs `dotnet ef migrations add` and applies it before the first deploy. This differs on
  purpose from ExperimentKit ADR-0010, which treats a host migration as breaking: this package's
  modules own host-visible tables, and additive migrations in minor releases are the shipped
  precedent (1.1.0).
- A release that needs a migration must list it under `### Upgrade notes` in `CHANGELOG.md`, name
  each new table and column, and has a README section "Update from X.Y" with the steps. The text says
  that the migration changes no data.
- A patch release has no schema change.
- All provider packages get the same schema change in the same release.
- The table and column names do not change. The stored JSON shapes only get new fields.
- The `StoreBilling.Entitlements` store of a host that did not migrate must not lose data: the
  new code does not delete rows that the old code wrote.

### Enums

- A new member of a public enum is allowed in a minor release, as `Store.Paddle` was in 1.2.0.
  It goes at the end, so the existing numeric values stay. A test pins the numeric values. This
  differs on purpose from ExperimentKit ADR-0010, which treats a new enum member as breaking,
  because StoreBilling enums are host-consumed with a documented `Unknown` and `default`-branch
  convention since 1.2.0, so growth is additive here.
- The XML documentation of each public enum says "More values can be added in a minor release".
- A host code that reads a library enum has a `default` branch (`docs/architecture.md`). The CHANGELOG
  entry of a new value says that a `switch` without a `default` branch gets warning CS8509.
- The values of an enum that the entitlements store writes as a number or a string (`GrantKind`,
  `SubscriptionEventType`, `SubscriptionEndReason`) are never renumbered or renamed.

### What a minor release can change

- Add a type, a member, an overload, an option with a default value that keeps the old behavior,
  an enum value, a package, a table, a nullable column or a non-unique index.
- Fix a defect. A fix that changes a documented behavior is breaking: wait for 2.0.0 or add an
  option that is off by default.
- Raise a dependency floor only as the next section allows.

A patch release has fixes only. It adds no public API, no schema change and no floor rise.

### Dependency ranges

- A package dependency has the form `[x.y.z, (x+1).0.0)`. The upper bound is the next major
  version. The EF Core package stays on one major version of EF Core for each target framework.
- The floor can rise only in a minor release. A patch release never raises it.
- A rise needs a reason: a security advisory, or an API that the package needs from the new floor.
- A rise gets a `### Changed` entry in `CHANGELOG.md` that says "Requires X y.z or later" and names
  the advisory, if there is one. A rise of a framework floor, a target framework or the .NET SDK
  needs a new major version.
- A new package dependency needs an ADR (ADR-0003).
- A new package in the repository is allowed in a minor release. It starts with no baseline for
  package validation (see "Public API").

### Deprecation

- Mark a member `[Obsolete("Use X. Removed in 2.0.")]`. The message names the replacement and the
  major version that removes it. The warning is not an error in 1.x.
- A deprecated member stays for at least one minor release and is removed only in the next major
  release. It keeps its behavior and its tests.
- A deprecation is under `### Deprecated` in the release that adds it. The removal is under
  `### Breaking` of the major release. A 1.x release has no `### Breaking` section.
- A default body of an interface member can carry `[Obsolete]`, as any member can. The attribute
  comes with the test changes of issue #84, not with this policy: it makes each test call site warn,
  and the build treats warnings as errors. Until then, the deprecation of such a member is a
  `<remarks>` text in the XML documentation and an entry under `### Deprecated`. In 2.0 the member
  becomes abstract, or the body stays if a correct default exists.
- Members that are planned for removal in 2.0:
  - `IEntitlementService.RevokeGrantAsync(Guid, string, string?, CancellationToken)`. Use the
    overload with `EntitlementSubject`, which checks the owner of the grant.
  - `IEntitlementStore.UpsertStoreGrantAsync`. Use `ApplyStoreGrantAsync`. In 2.0 the upsert
    becomes a member of the implementation only, and `ApplyStoreGrantAsync` is the required member.
  - The paging default body of `IEntitlementStore.FindManualGrantAsync`. The member stays. In 2.0 it
    has no default body, because a read of the full history costs more for each grant. In 1.x this
    default body has no `[Obsolete]` attribute, because the member stays in 2.0 and an attribute would
    warn every caller of a member that still works, so its deprecation is the `<remarks>` text and a
    `### Deprecated` CHANGELOG entry.
  The `[Obsolete]` attributes of these members come in a separate pull request (issue #84). They
  need changes to many call sites, including the 6 test calls of the `Guid` overload of
  `RevokeGrantAsync` and the 126 test calls of `UpsertStoreGrantAsync`, and the build treats
  warnings as errors.

### CHANGELOG markers

- Use these headings under a version: `### Added`, `### Changed`, `### Deprecated`, `### Fixed`,
  `### Upgrade notes`, and `### Breaking` (major releases only).
- A release that needs a host action (a migration, a `default` branch, a new required setting) has
  `### Upgrade notes`.
- Each entry under `### Changed` or `### Fixed` of a 1.x release says whether the public API changes.

### Review rule

A pull request that changes the public API, a wire or storage contract, or a dependency range
names the rule of this ADR that it follows. `CONTRIBUTING.md` links this ADR.

## Consequences

- A host on 1.x updates a minor or patch version with no source change in the normal case. It
  applies each host step that the CHANGELOG names, such as an additive migration, a `BEGIN IMMEDIATE`
  transaction on SQLite or a `default` branch.
- A new store member needs a default body or an optional interface, so some code has one more
  run-time check.
- Breaking changes collect for 2.0.0. `[Obsolete]`, `CHANGELOG.md` and this ADR track them.
- The 1.1.0 migration and the 1.2.0 `Store.Paddle` value follow this policy. Neither changes.
- Package validation, the shipped API files and the enum value tests enforce this policy. The check
  that an enum has the documentation sentence, the unknown-field tests of each parser, and a
  CHANGELOG format check do not exist yet. Follow-up issues track them.
