# Plan: entitlements admin queries (#51, #52, #53)

Status: IMPLEMENTED (plan approved at round 1; deviations at the end).
Issues: #51 (revoke a manual grant only for its subject), #52 (list the products seen in store
grants), #53 (counts for a catalog change, public reason limit, event 6011).
Consumer: an admin tool on top of `StoreBilling.Entitlements` (for example AdminKit). It shows the
grants of one user, imports products into the catalog, and warns before it removes an entitlement
or a product.

## Implementation plan

**Approach.** The package implements `IEntitlementService`, and hosts implement
`IEntitlementStore`. So the two interfaces grow in different ways:

- `IEntitlementStore` gets a member only when a correct default body is possible with the current
  members (a default interface method). A host store compiles and works without a change. The
  shipped stores override the default with one query.
- A query that needs a scan of all subjects (#52, #53) has no correct default. It goes into a new
  optional interface `IEntitlementAdminQueries`. The two shipped stores implement it. A host store
  can implement it later; until then, the admin tool hides the feature.
- `IEntitlementService` gets one abstract member (#51). Hosts do not implement it (the
  implementation is internal); only a hand-written test fake breaks. This is a pre-1.0 break,
  listed under "Changed" (ADR-0004).

One PR for the three issues: they change the same files (`IEntitlementStore.cs`, both stores, the
store contract tests, `PublicAPI.Unshipped.txt`, `CHANGELOG.md`). Three PRs would conflict on each
file, and the total diff is small.

**Contracts** (`StoreBilling.Entitlements` unless stated).

```csharp
// #51 — IEntitlementStore, default interface method. Default body: pages
// ListManualGrantsAsync(subject, skip, 100) until the ID is found or a page is short.
Task<ManualGrant?> FindManualGrantAsync(EntitlementSubject subject, Guid id, CancellationToken ct = default);

// #51 — IEntitlementService, new overload (abstract). Finds the grant with FindManualGrantAsync;
// null (unknown ID or other subject) gives false and writes nothing. Then the existing
// store.RevokeManualGrantAsync(id, ...). The subject of a grant never changes, so the two calls
// are safe without a transaction. Same argument checks and log event as the Guid-only overload.
Task<bool> RevokeGrantAsync(EntitlementSubject subject, Guid grantId, string revokedBy, string? reason = null, CancellationToken ct = default);

// #52, #53 — new optional interface, implemented by InMemoryEntitlementStore and
// EntityFrameworkEntitlementStore (StoreBilling.Entitlements.EntityFrameworkCore).
public interface IEntitlementAdminQueries
{
    // Distinct (Store, ProductId, PlanId, OfferId) of the line items of all store grants
    // (superseded grants included), newest LastObservedAt first. limit: 1..1000.
    Task<IReadOnlyList<ObservedProduct>> ListObservedProductsAsync(int limit, CancellationToken ct = default);

    // Distinct subjects with a manual grant for the key that is not revoked and has not ended
    // (EndsAt is null or after now). A grant that starts later counts.
    Task<int> CountManualGrantSubjectsAsync(string entitlementKey, DateTimeOffset now, CancellationToken ct = default);

    // Distinct subjects with a store grant that gives access at now (StoreGrant.GrantsAccess) and has
    // a line item that matches one of the products (ProductRef.Matches plus the same Store).
    // Pass all products of an entitlement to count each subject once. products: 1 or more.
    Task<int> CountStoreGrantSubjectsAsync(IReadOnlyCollection<ProductRef> products, DateTimeOffset now, CancellationToken ct = default);
}

/// A product as the store grants show it. Product.PlanId / OfferId null = the line item had none.
public sealed record ObservedProduct(ProductRef Product, DateTimeOffset LastObservedAt);

// #53 — ManualGrantRequest (const, so a caller can use it in [StringLength(...)]).
public const int MaxReasonLength = 500;   // EntitlementService.MaxReasonLength is removed and uses this.
```

DI: `UseInMemoryStore` and `UseEntityFrameworkCoreStore<TContext>` also `TryAdd` an
`IEntitlementAdminQueries` registration that resolves to the same concrete store type (singleton /
scoped, as the store). A host with its own store gets no registration;
`GetService<IEntitlementAdminQueries>()` gives null.

**#53, event 6011.** Docs only, no new option. The warning comes once per stored version and seed
version pair in a process, and it is correct: the in-code catalog is old. A host that edits the
catalog at run time and keeps the seed for an empty database filters the log category
`StoreBilling.Entitlements.EntityFrameworkCore.EntityFrameworkEntitlementCatalogStore` (6011 is
its only event). Add this to the XML docs of `seedCatalogIfEmpty`, the host guide and
`docs/architecture.md`.

**Files.**

- `src/StoreBilling.Entitlements/Storage/IEntitlementStore.cs` — changed — `FindManualGrantAsync` (DIM).
- `src/StoreBilling.Entitlements/Storage/IEntitlementAdminQueries.cs` — new — interface + `ObservedProduct`.
- `src/StoreBilling.Entitlements/Storage/InMemoryEntitlementStore.cs` — changed — override + admin queries.
- `src/StoreBilling.Entitlements/Service/IEntitlementService.cs`, `EntitlementService.cs` — changed — overload.
- `src/StoreBilling.Entitlements/Service/AccessSet.cs` — changed — `ManualGrantRequest.MaxReasonLength`.
- `src/StoreBilling.Entitlements/DependencyInjection/EntitlementsBuilder.cs` — changed — registration.
- `src/StoreBilling.Entitlements.EntityFrameworkCore/EntityFrameworkEntitlementStore.cs`,
  `Internal/EntitlementsSql.cs` — changed — find by ID and subject (primary key); observed products
  (`CROSS JOIN LATERAL jsonb_array_elements(items::jsonb)`, `GROUP BY`, `max(observed_at)`);
  `count(DISTINCT (subject_type, subject_id))` with the active predicate of `ListActiveGrantsAsync`.
- `.../DependencyInjection/EntityFrameworkEntitlementsBuilderExtensions.cs` — changed — registration, 6011 docs.
- `PublicAPI.Unshipped.txt` (both packages); `src/StoreBilling.Entitlements/CompatibilitySuppressions.xml`
  — new — CP0006 for the new `IEntitlementService` member only.
- `Directory.Build.props` — `PackageValidationBaselineVersion` 0.2.0 → 0.2.1 (the props comment
  says to raise it after each release; 0.2.1 is on nuget.org for all packages).
- `CHANGELOG.md` `[Unreleased]` (Added; Changed: the new `IEntitlementService` member),
  `docs/architecture.md` (Entitlements), `docs/guides/host-integration.md`, `README.md` (admin
  queries, 6011), ADR-0004 (a short "Extending interfaces" section: the rule in "Approach").

**Data.** No schema change, no migration. The EF queries read the existing tables. The observed
product and count queries scan the store grants table; they are admin queries, not request paths.

**Tests** (tests first). The shared contract `tests/.../Storage/EntitlementStoreContract.cs` runs
on the in-memory and the PostgreSQL store.

- T1 (#51) Find: own grant found; other subject gives null; unknown ID gives null.
- T2 (#51) The default body: a store that does not override `FindManualGrantAsync` (the test
  decorator) finds a grant on page 3 (250 grants).
- T3 (#51) `ManualGrantServiceTests`: revoke with the wrong subject gives false and the grant is
  not changed; the right subject gives true; already revoked gives false; argument checks.
- T4 (#52) Distinct keys, newest first, limit applied, the same product in two stores gives two
  rows, null plan and offer kept, limit 0 or 1001 throws.
- T5 (#53) Manual counts: revoked and ended excluded, future included, two grants of one subject
  count once. Store counts: superseded, expired and other-store grants excluded, null plan matches
  any plan, two products of one subject count once, empty products throws.
- T6 (#53) `GrantAsync` with `MaxReasonLength + 1` characters throws; with `MaxReasonLength` it works.
- T7 DI: `IEntitlementAdminQueries` resolves for both `Use…Store` methods; null for a host store.

**Version.** Next release 0.3.0 (minor: new API, plus the pre-1.0 `IEntitlementService` break).
Host stores need no change.

**Risks and open questions** (default in bold).

- Q1. `IEntitlementService` overload: **abstract + CP0006 suppression** — or a default body that
  throws `NotSupportedException` (no break for fakes, but a runtime failure).
- Q2. #53 event 6011: **docs only** — or a new `UseEntityFrameworkCoreStore` overload with a
  seed mode (`None`, `IfEmpty`, `IfEmptyAndWarn`); an optional parameter on the current method
  would be a binary break.
- Q3. Counts: **distinct subjects with current access** (store) and **not ended** (manual) — or
  counts of grants, or also on-hold and paused subscriptions.
- Q4. DI registration of `IEntitlementAdminQueries`: **yes, in both `Use…Store` methods** — or
  no registration (the caller casts the store).
- Risk: a host store with many manual grants per subject pays a paged scan in the default
  `FindManualGrantAsync` until it overrides it. The XML docs say so.

## Deviations from the plan

- Manual grant count: the predicate is `revoked_at IS NULL AND (ends_at IS NULL OR ends_at > now)`,
  not the read-path predicate (that one has `starts_at <= now`), so a grant that starts later
  counts (plan review).
- DI: `IEntitlementAdminQueries` is registered scoped in both `Use…Store` methods and resolves the
  registered `IEntitlementStore` with a cast (plan review). It is not the concrete store type, so a
  host store that was registered first is the one that the queries read. Scoped for the in-memory
  store too: a scoped registration is valid over a singleton and over a scoped host store.
- The new `IEntitlementService.RevokeGrantAsync` overload has a narrow `#pragma` for RS0026
  (overloads with optional parameters): the first parameter types differ, so no call matches both.
