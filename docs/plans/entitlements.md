# Plan: entitlements model (product → entitlement → feature)

Status: PLAN, round 2. The round 1 review (CHANGES) is addressed: supersede only after the new
purchase is paid (5.1 step 6), refunds and revokes win over the binding checks (5.1 step 0),
PostgreSQL-only atomic writes (4), a filtered read query and a singleton catalog cache (5.3), the
Stripe key and one token rule (5.1 step 3, 7). Q1–Q9 are decisions (section 13). No production
code until the plan is approved.
Issue: #37. Related: #38 (Stripe as a third store; this model must fit it), and the consumer
AdminKit (`YuraBerez/admin-kit-dotnet#12`): its subscriptions module maps store products to
entitlements and shows and creates manual grants. AdminKit combines grants through
`StoreBilling.Entitlements` (maintainer decision), so it adds no access rules of its own.
Source of truth: [architecture](../architecture.md), [ADRs](../adr/README.md),
[host integration guide](../guides/host-integration.md). When this plan must change the
architecture text or an ADR, it says so in section 10.

## 1. Scope

In scope:

- Additive core changes that the catalog needs (section 3.1): the Google base plan and the
  Stripe price per line item, the line items of a subscription, and the time a snapshot was read.
- New package `StoreBilling.Entitlements`: catalog model (product → entitlement → feature), an
  in-code catalog, subjects, manual grants, `ApplyAsync` and `RefreshAsync` from snapshots,
  `HasFeatureAsync` and `GetAccessAsync` computed at read time, storage contracts and an in-memory
  store.
- New package `StoreBilling.Entitlements.EntityFrameworkCore`: the storage model for a host
  `DbContext` and an EF Core store. PostgreSQL only (section 4, Q1).
- ADR-0006 (entitlements as an optional stateful layer, amends ADR-0001 and ADR-0003) and ADR-0007
  (EF Core storage shape).
- Host guide and architecture updates.

Out of scope (0.2): consumables and quantities, partial refunds, transfer of a store purchase to
another subject (Q8), more than one app per registration (Q5, section 6), notification inbox
storage, a ready-made reconciliation job, events or an outbox, the Stripe package itself (#38).

## 2. Requirements from the host guide (the rules this package enforces)

| # | Rule (host guide, "Access rules") | Where |
|---|---|---|
| R1 | A missing `AccountToken` binds to nobody: no grant | 5.1 step 3 |
| R2 | Compare `AccountToken` with the subject's token as UUIDs (case does not matter); a mismatch gives no grant | 5.1 step 3 |
| R2a | The token check only stops a grant. It never stops a snapshot that removes access from a stored purchase | 5.1 step 0 |
| R3 | Grant from `snapshot.ProductIds` / line items, never from `PurchaseProof.ProductId` | 5.1: the API takes only snapshots |
| R4 | Only `Active` (before `ExpiresAt`) and `GracePeriod` (before `GracePeriodEndsAt`) grant; `Pending`, `OnHold`, `Paused`, `Expired`, `Unknown` do not | 5.3, `GrantsAccess(now)` |
| R5 | Remove access at once on `Refunded` and `Revoked`, not at the end of the period | 5.3: the stored status is read at every check |
| R6 | Decide from a fresh snapshot; the last fresh snapshot wins | 5.2 |
| R7 | Keep `SubscriptionId` unique per user | 5.1 step 4, unique key in storage |
| R8 | Do not cache the access result | 5.3: computed at read time with `now` |
| R9 | An upgrade, downgrade or resubscription on Google Play gives a new token with `LinkedPurchaseToken`; the old purchase stops granting when the new one is paid, not before | 5.1 step 6 |

## 3. Public API

### 3.1 Core additions (`StoreBilling`, additive, PR-A)

Reason: today `SubscriptionSnapshot` has only `ProductIds`. A catalog that maps a Google base
plan or a Stripe price to an entitlement cannot see those values. A Google subscription with
add-ons and a Stripe subscription with several items have one end date per item.

```csharp
public sealed record LineItem
{
    // existing: ProductId, Quantity, PurchaseOptionId, OfferId

    /// Google Play: base plan ID (subscriptions) or purchase option ID (one-time products,
    /// the same value as PurchaseOptionId, so the catalog has one match rule).
    /// Stripe: price ID. App Store: null.
    public string? PlanId { get; init; }

    /// The end of the paid period of this item, if the store gives one per item.
    /// Google Play: lineItems[].expiryTime. Stripe: items[].current_period_end. App Store: null.
    public DateTimeOffset? ExpiresAt { get; init; }
}

public sealed record SubscriptionSnapshot
{
    // existing members unchanged; ProductIds stays

    /// The items of the subscription. Empty when the store mapping does not fill it.
    /// App Store: one item (productId, offerIdentifier). Google Play: lineItems[].
    public IReadOnlyList<LineItem> LineItems { get; init; } = [];

    /// When the library read this state from the store: the clock time just before the API call,
    /// or the signed date of the payload for a snapshot taken from a signed notification.
    /// Null only for a snapshot that the host builds itself.
    public DateTimeOffset? ObservedAt { get; init; }
}

public sealed record PurchaseSnapshot
{
    public DateTimeOffset? ObservedAt { get; init; }   // same meaning
}
```

Mapper changes: `GooglePlayMapper` fills `LineItems` (`productId`, `offerDetails.basePlanId` →
`PlanId`, `offerDetails.offerId` → `OfferId`, `expiryTime` → `ExpiresAt`) and sets
`PlanId = purchaseOptionId` on one-time line items. `AppStoreMapper` fills one line item
(`productId`, `offerIdentifier` → `OfferId`). Both verifiers set `ObservedAt` from `TimeProvider`
just before the API call that returns the state (a lower bound of the time the store built it;
see 5.2). The notification parsers set `ObservedAt` to `signedDate` (App Store) and to the time
before the fetch when `ResolveState = true` (Google Play).

`ObservedAt` is a new field and not a version from the store. It is the best order key the
library has (section 5.2, risk table).

These changes are additive and go in 0.2.0. The CHANGELOG says that the record equality of
`SubscriptionSnapshot` and `PurchaseSnapshot` now includes `ObservedAt` (and `LineItems`, by
reference, like `ProductIds`), so two reads of the same state are not equal any more.

### 3.2 `StoreBilling.Entitlements` — catalog

```csharp
namespace StoreBilling.Entitlements;

/// Who holds access. Type separates user kinds in one host ("user", "customer", "device").
public sealed record EntitlementSubject(string Type, string Id)
{
    public const string DefaultType = "user";
    public static EntitlementSubject User(string id) => new(DefaultType, id);
}

/// A store product as the catalog sees it. A null PlanId or OfferId matches any value.
public sealed record ProductRef
{
    public required Store Store { get; init; }
    public required string ProductId { get; init; }   // App Store / Google product ID, Stripe prod_…
    public string? PlanId { get; init; }              // Google base plan or purchase option, Stripe price_…
    public string? OfferId { get; init; }             // Google offer ID, App Store offer identifier
    public bool Matches(LineItem item);
}

public sealed record FeatureDefinition(string Key) { public string? DisplayName { get; init; } }

public sealed record EntitlementDefinition(string Key)
{
    public string? DisplayName { get; init; }
    public IReadOnlyList<string> FeatureKeys { get; init; } = [];
}

/// A known store product. EntitlementKeys may be empty: the product is known but grants nothing.
public sealed record ProductMapping(ProductRef Product)
{
    public string? DisplayName { get; init; }
    public IReadOnlyList<string> EntitlementKeys { get; init; } = [];
}

/// An immutable, validated catalog. Version changes on every save (optimistic concurrency).
public sealed class EntitlementCatalog
{
    public static EntitlementCatalog Empty { get; }
    public string Version { get; }
    public IReadOnlyList<FeatureDefinition> Features { get; }
    public IReadOnlyList<EntitlementDefinition> Entitlements { get; }
    public IReadOnlyList<ProductMapping> Products { get; }

    /// Throws StoreConfigurationException on a bad key, a duplicate, or a reference to an
    /// unknown feature or entitlement.
    public static EntitlementCatalog Create(IEnumerable<FeatureDefinition> features,
        IEnumerable<EntitlementDefinition> entitlements, IEnumerable<ProductMapping> products,
        string? version = null);

    /// Union of the entitlement keys of every mapping that matches the item.
    public IReadOnlySet<string> ResolveEntitlements(Store store, LineItem item);
    public IReadOnlySet<string> ResolveFeatures(IEnumerable<string> entitlementKeys);
}

public interface IEntitlementCatalogProvider
{
    ValueTask<EntitlementCatalog> GetCatalogAsync(CancellationToken ct = default);
}

/// A catalog that an admin UI can edit. Whole-catalog save: the catalog is small, and one
/// version check covers every edit.
public interface IEntitlementCatalogStore : IEntitlementCatalogProvider
{
    /// Returns false when expectedVersion is not the stored version (someone saved first).
    Task<bool> SaveCatalogAsync(EntitlementCatalog catalog, string expectedVersion,
        CancellationToken ct = default);
}
```

Rules:

- Keys: `^[a-z0-9][a-z0-9._-]{0,63}$`, ordinal compare. Product, plan and offer IDs are store
  values and are compared ordinal, without a format check.
- Matching is a union. A mapping without `PlanId` grants for every plan of the product. To give
  a plan less, the host maps the plans one by one and does not map the bare product. No
  "most specific wins" rule: it is harder to explain in an admin UI and is not needed.
- `PlanId` examples: Google `premium` + base plan `monthly`; Stripe `prod_123` + `price_456`. App
  Store has no plans: the product ID is the plan.
- Store grants keep line items, not entitlement keys (5.1). The catalog is applied at read time,
  so a new mapping takes effect for old purchases without a reprocess.
- A manual grant or a mapping that names an entitlement that is no longer in the catalog gives
  nothing. `GetAccessAsync` lists it in `UnknownEntitlementKeys`, so an admin UI can show it.

### 3.3 `StoreBilling.Entitlements` — grants and storage

```csharp
public enum GrantKind { Subscription, Purchase }

/// One store subscription or purchase, bound to one subject. Fields come from the last applied
/// snapshot. ToString() hides StoreKey for Google Play (it is the purchase token).
public sealed record StoreGrant
{
    public required Store Store { get; init; }
    public required StoreEnvironment Environment { get; init; }
    public required GrantKind Kind { get; init; }
    public required string StoreKey { get; init; }         // SubscriptionId, or PurchaseToken ?? TransactionId
    public required EntitlementSubject Subject { get; init; }
    public string? AccountToken { get; init; }
    public required IReadOnlyList<LineItem> Items { get; init; }
    public SubscriptionStatus? SubscriptionStatus { get; init; }   // Kind = Subscription
    public PurchaseState? PurchaseState { get; init; }             // Kind = Purchase
    public DateTimeOffset? ExpiresAt { get; init; }
    public DateTimeOffset? GracePeriodEndsAt { get; init; }
    public string? LinkedStoreKey { get; init; }                   // LinkedPurchaseToken of the last snapshot
    public string? SupersededBy { get; init; }                     // StoreKey of the new purchase
    public required DateTimeOffset ObservedAt { get; init; }
    public required DateTimeOffset UpdatedAt { get; init; }

    public bool GrantsAccess(DateTimeOffset now);   // R4/R5 + SupersededBy is null
}

public sealed record ManualGrant
{
    public required Guid Id { get; init; }
    public required EntitlementSubject Subject { get; init; }
    public required string EntitlementKey { get; init; }
    public required DateTimeOffset StartsAt { get; init; }
    public DateTimeOffset? EndsAt { get; init; }          // null = no end
    public required string Reason { get; init; }          // required, not empty, max 500
    public required string GrantedBy { get; init; }       // the actor ID, host-defined
    public required DateTimeOffset GrantedAt { get; init; }
    public DateTimeOffset? RevokedAt { get; init; }
    public string? RevokedBy { get; init; }
    public string? RevokeReason { get; init; }

    public bool IsActive(DateTimeOffset now) =>
        RevokedAt is null && StartsAt <= now && (EndsAt is null || now < EndsAt);
}

public enum StoreGrantWriteResult { Inserted, Updated, Stale, BoundToOtherSubject }

public interface IEntitlementStore
{
    Task<StoreGrant?> FindStoreGrantAsync(Store store, string storeKey, CancellationToken ct = default);

    /// Atomic compare-and-set on (Store, StoreKey):
    /// - no row: insert → Inserted;
    /// - row with another Subject: no write → BoundToOtherSubject;
    /// - row with ObservedAt >= grant.ObservedAt: no write → Stale;
    /// - else update every snapshot field; Subject and SupersededBy are kept → Updated.
    Task<StoreGrantWriteResult> UpsertStoreGrantAsync(StoreGrant grant, CancellationToken ct = default);

    /// Sets SupersededBy on the old row if it is null. Idempotent. No-op if the row is absent.
    /// The service calls it only when the new grant gives access (5.1 step 6).
    Task MarkSupersededAsync(Store store, string oldStoreKey, string newStoreKey,
        CancellationToken ct = default);

    /// Read path (5.3): only rows that can give access at now, filtered in the query:
    /// store grants with SupersededBy null and (Active and ExpiresAt null or > now, or
    /// GracePeriod and GracePeriodEndsAt null or > now, or PurchaseState Purchased);
    /// manual grants with RevokedAt null, StartsAt <= now and EndsAt null or > now.
    Task<ActiveGrants> ListActiveGrantsAsync(EntitlementSubject subject, DateTimeOffset now,
        CancellationToken ct = default);

    /// Admin view: the whole history of the subject, newest first, paged.
    Task<IReadOnlyList<StoreGrant>> ListStoreGrantsAsync(EntitlementSubject subject, int skip, int take,
        CancellationToken ct = default);

    /// For a reconciliation job: grants not superseded, with ExpiresAt before expiresBefore and
    /// ObservedAt before observedBefore, oldest ObservedAt first.
    Task<IReadOnlyList<StoreGrant>> ListStoreGrantsToRefreshAsync(DateTimeOffset expiresBefore,
        DateTimeOffset observedBefore, int limit, CancellationToken ct = default);

    Task AddManualGrantAsync(ManualGrant grant, CancellationToken ct = default);

    /// Sets RevokedAt/RevokedBy/RevokeReason if RevokedAt is null. False if absent or already revoked.
    Task<bool> RevokeManualGrantAsync(Guid id, DateTimeOffset revokedAt, string revokedBy,
        string? reason, CancellationToken ct = default);

    Task<IReadOnlyList<ManualGrant>> ListManualGrantsAsync(EntitlementSubject subject, int skip, int take,
        CancellationToken ct = default);

    /// Account deletion: removes the subject's store grants and manual grants.
    Task DeleteSubjectAsync(EntitlementSubject subject, CancellationToken ct = default);
}
```

```csharp
public sealed record ActiveGrants(IReadOnlyList<StoreGrant> StoreGrants, IReadOnlyList<ManualGrant> ManualGrants);
```

`InMemoryEntitlementStore` and `InMemoryEntitlementCatalogStore` ship in the package, for tests,
samples and one-instance hosts. Their XML docs say "data is lost on restart; not for more than one
instance".

### 3.4 `StoreBilling.Entitlements` — service

```csharp
public enum ApplyOutcome
{
    Applied,                 // stored (inserted or updated)
    Stale,                   // an equal or newer snapshot is already stored
    NotBound,                // RefreshAsync: no stored grant and no linked grant to inherit from
    AccountTokenMissing,     // R1
    AccountTokenMismatch,    // R2
    BoundToOtherSubject,     // R7
    EnvironmentNotAccepted,  // options.AcceptedEnvironments
    MissingStoreKey,         // a purchase without PurchaseToken and TransactionId
}

public sealed record ApplyResult(ApplyOutcome Outcome, StoreGrant? Grant)
{
    public bool Succeeded => Outcome is ApplyOutcome.Applied or ApplyOutcome.Stale;

    /// Set when a snapshot that removes access was stored although a binding check failed
    /// (5.1 step 0): AccountTokenMissing, AccountTokenMismatch or BoundToOtherSubject.
    public ApplyOutcome? BindingIssue { get; init; }

    /// True when this call marked the linked old purchase as superseded.
    public bool SupersededLinked { get; init; }
}

public sealed record ActiveEntitlement(string Key)
{
    public DateTimeOffset? EndsAt { get; init; }   // latest end of all sources; null = no end
    public IReadOnlyList<StoreGrant> StoreSources { get; init; } = [];
    public IReadOnlyList<ManualGrant> ManualSources { get; init; } = [];
}

public sealed record AccessSet(EntitlementSubject Subject, DateTimeOffset EvaluatedAt)
{
    public IReadOnlyList<ActiveEntitlement> Entitlements { get; init; } = [];
    public IReadOnlySet<string> Features { get; init; }
    public IReadOnlySet<string> UnknownEntitlementKeys { get; init; }
    public bool HasFeature(string featureKey);
    public bool HasEntitlement(string entitlementKey);
}

public sealed record ManualGrantRequest(EntitlementSubject Subject, string EntitlementKey,
    string Reason, string GrantedBy)
{
    public DateTimeOffset? StartsAt { get; init; }   // null = now
    public DateTimeOffset? EndsAt { get; init; }
}

public interface IEntitlementService
{
    /// First binding (purchase or app-start verification): the host knows the subject and the
    /// subject's account token.
    Task<ApplyResult> ApplyAsync(SubscriptionSnapshot snapshot, EntitlementSubject subject,
        string? subjectAccountToken, CancellationToken ct = default);
    Task<ApplyResult> ApplyAsync(PurchaseSnapshot snapshot, EntitlementSubject subject,
        string? subjectAccountToken, CancellationToken ct = default);

    /// Worker and reconciliation path: the subject comes from the stored grant, or from the
    /// grant of LinkedPurchaseToken.
    Task<ApplyResult> RefreshAsync(SubscriptionSnapshot snapshot, CancellationToken ct = default);
    Task<ApplyResult> RefreshAsync(PurchaseSnapshot snapshot, CancellationToken ct = default);

    Task<bool> HasFeatureAsync(EntitlementSubject subject, string featureKey,
        DateTimeOffset? now = null, CancellationToken ct = default);
    Task<bool> HasEntitlementAsync(EntitlementSubject subject, string entitlementKey,
        DateTimeOffset? now = null, CancellationToken ct = default);
    Task<AccessSet> GetAccessAsync(EntitlementSubject subject,
        DateTimeOffset? now = null, CancellationToken ct = default);

    Task<ManualGrant> GrantAsync(ManualGrantRequest request, CancellationToken ct = default);
    Task<bool> RevokeGrantAsync(Guid grantId, string revokedBy, string? reason = null,
        CancellationToken ct = default);
}
```

`now = null` means `TimeProvider.GetUtcNow()`. Expected business results are `ApplyOutcome`
values, not exceptions (ADR-0002). Exceptions: `ArgumentException` for caller misuse (empty
reason, bad key, `EndsAt <= StartsAt`), `StoreConfigurationException` for a bad catalog,
exceptions of the host's store unchanged.

### 3.5 DI

```csharp
services.AddStoreBilling()
    .AddAppStore(...)
    .AddGooglePlay(...)
    .AddEntitlements(e => e
        .AddFeature("offline_maps")
        .AddFeature("no_ads")
        .AddEntitlement("premium", "offline_maps", "no_ads")
        .MapProduct(Store.AppStore, "premium_monthly", "premium")
        .MapProduct(new ProductRef { Store = Store.GooglePlay, ProductId = "premium", PlanId = "monthly" }, "premium")
        .MapProduct(Store.GooglePlay, "lifetime_unlock", "premium")
        .Configure(o => o.AcceptedEnvironments = StoreEnvironments.Production | StoreEnvironments.Sandbox)
        .UseInMemoryStore());

// or, with the EF Core package:
//      .UseEntityFrameworkCoreStore<AppDbContext>(seedCatalogIfEmpty: true)
```

- `AddEntitlements` registers `IEntitlementService` (scoped, because an EF store is scoped),
  `EntitlementCatalogCache` (singleton, 5.3),
  `EntitlementOptions` (`AcceptedEnvironments`, `RequireAccountToken = true`,
  `CatalogCacheDuration = 30 s`), and `TimeProvider.System` with `TryAdd`.
- The in-code catalog becomes a read-only `IEntitlementCatalogProvider`. With a store that holds
  the catalog (EF), the in-code catalog is only a seed for an empty database (Q6). When the stored
  catalog differs from the in-code one, the first load logs a Warning (event 6011).
- A host that binds the catalog from configuration builds a `CatalogDefinition` (plain POCO lists
  of features, entitlements and products) from its own `IConfiguration` and calls
  `e.AddCatalog(definition)`. The package takes no `Microsoft.Extensions.Configuration`
  dependency, and the host chooses reflection or the binder source generator (AOT).

## 4. Package split and dependencies

```text
StoreBilling                         (unchanged deps: DI.Abstractions)
  ▲
StoreBilling.Entitlements            deps: StoreBilling, Microsoft.Extensions.Options,
  ▲                                        Microsoft.Extensions.Logging.Abstractions
  │                                  IsAotCompatible = true
StoreBilling.Entitlements.EntityFrameworkCore
                                     deps: StoreBilling.Entitlements,
                                           Microsoft.EntityFrameworkCore.Relational
                                           (8.0.x for net8.0, 10.0.x for net10.0)
                                     PostgreSQL only (Npgsql provider from the host)
                                     not AOT-compatible (EF Core)
```

- The entitlements package does not depend on a store package. Stripe (#38) adds `Store.Stripe`
  to the core enum; the catalog accepts it with no change.
- The core stays stateless (ADR-0001). The state lives only in the two new packages, and only
  through a store that the host picks.
- EF Core version per target: the lowest supported major for each TFM, so a host on a newer
  minor or major (EF 9 on net8.0) gets the higher version from NuGet. Npgsql is a test-only
  dependency.

### Why the EF Core package is in this plan (not deferred)

AdminKit 0.2 needs manual grants and an editable catalog in PostgreSQL. A host without AdminKit
needs the same tables for store grants. If each consumer writes its own `IEntitlementStore`,
the compare-and-set (5.2) is written several times, and that is the part that is easy to get wrong.
So the package ships, in the last PR (PR-D), after the model is stable. If the review prefers to
defer it, PR-A to PR-C are useful alone with a host-written store. Decision: ship it (Q1).

### Shape of the EF Core package (ADR-0007)

PostgreSQL only. The package does not claim SQLite or other providers: the atomic writes below
use PostgreSQL SQL, and EF SQLite cannot compare or order `DateTimeOffset` in SQL. At startup the
store checks `Database.ProviderName` and throws `StoreConfigurationException` for another
provider. The package references `Microsoft.EntityFrameworkCore.Relational` only; the host
already references `Npgsql.EntityFrameworkCore.PostgreSQL`.

The model is applied to the host's own `DbContext`, like ASP.NET Core Identity. No own
`DbContext`, no shipped migrations:

```csharp
public interface IEntitlementsDbContext   // the host's DbContext implements it
{
    DbSet<StoreGrantEntity> StoreBillingStoreGrants { get; }
    DbSet<ManualGrantEntity> StoreBillingManualGrants { get; }
    DbSet<CatalogEntity> StoreBillingCatalog { get; }
}

protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.ApplyStoreBillingEntitlements(schema: "billing", tablePrefix: "");
}
```

Reasons: the host owns migrations, the schema and the transaction. AdminKit puts the tables in
its own context (schema `admin`, prefix `billing_`) and gets one transaction with its audit entry.

Tables: `store_grants` (PK `id`, unique `(store, store_key)`, index `(subject_type, subject_id)`,
partial index `(subject_type, subject_id) WHERE superseded_by IS NULL` for the read path, index
`(expires_at, observed_at)` for reconciliation; line items in a `text` JSON column `items`),
`manual_grants` (PK `id`, index `(subject_type, subject_id)`), `catalog` (one row: PK `id = 1`,
`version`, `definition` JSON text). JSON is written with the source-generated `System.Text.Json`
context. One grant is one row, so every grant write is one statement.

Write rules:

- **Atomic compare-and-set.** `UpsertStoreGrantAsync` is one statement:
  `INSERT … ON CONFLICT (store, store_key) DO UPDATE SET <snapshot columns, items> WHERE
  store_grants.subject_type = EXCLUDED.subject_type AND store_grants.subject_id =
  EXCLUDED.subject_id AND store_grants.observed_at < EXCLUDED.observed_at RETURNING (xmax = 0)`.
  A returned row with `true` is `Inserted`, `false` is `Updated`. No returned row: one `SELECT`
  of the subject tells `BoundToOtherSubject` from `Stale`. `subject_*`, `superseded_by` and `id`
  are not in the `SET` list. Two parallel first inserts cannot fail on the unique index: the
  second one becomes the conditional update. A unique-index error never aborts the host's
  transaction.
- **Catalog.** Seed: `INSERT … ON CONFLICT (id) DO NOTHING`. Save: `UPDATE … SET version = @new,
  definition = @d WHERE id = 1 AND version = @expected`; zero rows → `false`.
- **Supersede and revoke.** `UPDATE … WHERE superseded_by IS NULL` and
  `UPDATE … WHERE revoked_at IS NULL`; one statement each.
- **SQL is built from the EF model** (schema, table and column names from `IEntityType`
  metadata, quoted) with all values as parameters. No string values in SQL text.
- **Transaction.** The store never calls `SaveChanges`, so it never flushes the host's tracked
  changes. Its statements run at once on the context's connection and join
  `Database.CurrentTransaction` when there is one. To commit a grant with its own data (AdminKit:
  with the audit entry), the host starts the transaction before the call. Without one, each
  statement commits alone, which is safe because each write is one statement. The XML docs and
  the README say this.
- **UTC.** Every `DateTimeOffset` is converted with `ToUniversalTime()` before it is written or
  used as a parameter (Npgsql rejects a non-zero offset for `timestamptz`). Reads return
  offset 0. A value converter on every time column enforces it for EF-tracked reads too.
- **Untracked reads, read-only entities (plan review round 2, for PR-D).** Every store read uses
  `AsNoTracking` (or raw SQL), so a read after a raw SQL write in the same context returns the new
  state, not a tracked old instance. The entities are read-only for the host: the interface does
  not expose public `DbSet`s that the host could load and save over a compare-and-set result (the
  store uses `Set<T>()` inside), or the docs mark them read-only. Test: read, upsert, read in one
  context returns the new state.

## 5. Behavior

### 5.1 `ApplyAsync(SubscriptionSnapshot snapshot, subject, subjectAccountToken)`

0. **A snapshot that removes access always lands (R2a, R5).** Find the row on
   `(Store, StoreKey)`. If it exists and the new snapshot does not give access
   (`GrantsAccess(now)` is false: `Refunded`, `Revoked`, `Expired`, `OnHold`, …), skip steps
   1 and 3 and the subject check: store the snapshot under the stored `Subject` (ordering of 5.2
   still applies). If a check would have failed, log a Warning (event 6003) and set
   `ApplyResult.BindingIssue`. Reason: the stored owner is known, and the App Store can change
   `appAccountToken` after a purchase. A token check must never keep access alive.
1. `snapshot.Environment` not in `AcceptedEnvironments` → `EnvironmentNotAccepted`.
2. `observedAt = snapshot.ObservedAt ?? now`. A null value is logged once per call at Debug.
3. Account binding (R1, R2), when `RequireAccountToken` (default). One compare function for all
   stores:

   | Snapshot token | Subject token | Result |
   |---|---|---|
   | null or empty | any | `AccountTokenMissing` |
   | any | null or empty | `AccountTokenMissing` |
   | UUID | UUID | equal as `Guid` → pass; else `AccountTokenMismatch` |
   | not a UUID | not a UUID | ordinal equal → pass; else `AccountTokenMismatch` (Stripe sends the host's own user ID, #38) |
   | UUID | not a UUID (or the other way) | `AccountTokenMismatch` |

   With `RequireAccountToken = false` the step is skipped; R7 still protects the binding.
4. `StoreGrant` from the snapshot: `StoreKey = SubscriptionId`; `Items = LineItems`, or one item
   per `ProductIds` entry when `LineItems` is empty (R3; a snapshot from an older store package);
   `LinkedStoreKey = LinkedPurchaseToken`.
5. `UpsertStoreGrantAsync` → `Inserted`/`Updated` → `Applied`; `Stale` → `Stale`;
   `BoundToOtherSubject` → `BoundToOtherSubject` (R7).
6. **Supersede only a paid replacement (R9).** If `LinkedStoreKey` is set and the result is
   `Applied` or `Stale`, read the stored grant. Only if it `GrantsAccess(now)` and the linked
   grant has the same `Subject` (no write for another owner, as in step 5), call
   `MarkSupersededAsync(store, LinkedStoreKey, StoreKey)`. A linked grant of another subject is
   skipped (log event 6008); it ends through its own snapshots. It is idempotent, so it is tried again on
   every later apply until the new purchase is paid. A `Pending`, `OnHold`, `Paused` or `Expired`
   new token never supersedes: the old purchase keeps the access it still pays for.
   Scenario: an upgrade is bought with a slow payment method. Token B (linked to A) is
   `Pending` → A keeps access. The payment is cancelled → B `Expired` → A keeps access. The user
   buys again → token C (linked to A) `Active` → A is superseded, C grants. A late snapshot of B
   changes nothing for A.
7. Return the stored grant.

`ApplyAsync(PurchaseSnapshot …)`: the same steps. `StoreKey = PurchaseToken ?? TransactionId`
(null → `MissingStoreKey`), `Items = LineItems`, `PurchaseState`, no expiry. Only `Purchased`
grants (R4). `Refunded` and `Canceled` stop it at once (R5, step 0).

### 5.2 Concurrency: newest snapshot wins

- The order key is `ObservedAt` (3.1). The store writes only when the new value is greater than
  the stored one, in one atomic statement (4). Equal values keep the stored row (`Stale`). So two
  workers that read the same subscription at t1 < t2 end with the t2 state in any order of writes.
- A notification snapshot carries the signed date of the payload. A fresh API read carries the
  clock time before its call (one rule for both stores). A read that starts after a notification
  arrives has a later `ObservedAt`, so it wins, as the host guide asks (R6).
- Why "before the call": the store builds the state between the start and the end of the call. A
  time taken after the response is later than the state by the latency, so a verify call in
  flight could beat an App Store `REFUND` that Apple signs during the call, and the refund would
  be `Stale`. A time taken before the call is a lower bound: such a refund (signed after the call
  started) wins. The cost is the other direction: a notification signed during the call, for a
  change that the response already shows, also wins; it carries the same or newer state.
- Not covered: two clocks with skew (two hosts read the store within the skew). The window is the
  host's clock skew. Risk table.
- `SupersededBy` and `Subject` are never changed by an update. A late snapshot of the old token
  cannot bring the old grant back.
- Manual grants have no ordering problem: insert once, revoke once (`RevokedAt is null`
  condition).

### 5.3 Read path (`GetAccessAsync`, `HasFeatureAsync`)

1. Get the catalog from `EntitlementCatalogCache` (singleton). For each catalog version it builds
   once: a lookup `(Store, ProductId) → ProductMapping[]` (then `PlanId`/`OfferId` match in
   memory) and `entitlement key → feature keys`. Invalidation: an entry lives for
   `CatalogCacheDuration` (30 s); a save through `IEntitlementCatalogStore` in this process
   replaces it at once; other instances see the save after at most 30 s.
2. `ListActiveGrantsAsync(subject, now)`: two filtered queries (3.3); expired, superseded,
   refunded and revoked rows and ended manual grants are not loaded. The cost does not grow with
   the history of the subject (each Google resubscription adds a row).
3. The service checks each returned row again in memory with the same rule
   (`SubscriptionSnapshot.GrantsAccess` and `StoreGrant.GrantsAccess` call one internal helper, so
   the SQL filter, the in-memory check and the core rule cannot drift; a test pins all three).
4. For an active store grant, each item with (`item.ExpiresAt` null or `> now`, or status
   `GracePeriod`) gives the catalog entitlements of the item.
5. Each manual grant gives its key.
6. Features are the union over the active entitlements. `EndsAt` per entitlement is the latest
   end of its sources (null if any source has no end).
7. No access result is written or cached (R8); only the catalog is cached.
   `HasFeatureAsync` = `GetAccessAsync(...).HasFeature(key)`.

The admin view uses `ListStoreGrantsAsync` / `ListManualGrantsAsync` (paged, full history).

### 5.4 `RefreshAsync(snapshot)` (worker and reconciliation)

1. Find the grant on `(Store, StoreKey)`. Found → 5.1 with its `Subject` (step 0 first).
   Account check for a snapshot that gives access: the table of 5.1 step 3 with the stored
   `AccountToken` as the subject token. Both null: pass only when `RequireAccountToken = false`
   (only then can a row without a token exist); else `AccountTokenMissing`.
2. Not found and `LinkedPurchaseToken` is set → find the linked grant. Found → bind the new grant
   to its subject (Google: the new purchase belongs to the owner of the old one), with the same
   account check against the linked grant's token. Then 5.1 steps 4–6 (supersede only when paid).
3. Else → `NotBound`. The host can find the subject from `snapshot.AccountToken` and call
   `ApplyAsync`.

### 5.5 Manual grants

- `GrantAsync`: checks the key format and that the entitlement is in the catalog (else
  `ArgumentException`), non-empty `Reason` (max 500), `GrantedBy`, `EndsAt > StartsAt`.
  `Id = Guid.CreateVersion7()` on net10.0 and `Guid.NewGuid()` on net8.0. `GrantedAt = now`.
- `RevokeGrantAsync`: sets `RevokedAt = now`. Access ends at once. A second revoke returns `false`.
- A manual grant never changes a store grant, and the other way round. Access is the union.
- Audit is the host's job (AdminKit writes its own audit entry). The record keeps who and why.

### 5.6 Logging

Event IDs 6001–6011: apply outcome other than `Applied`/`Stale` (Warning, with store,
environment and outcome, never the token or the account token), a removal stored with a binding
issue (6003, Warning), superseded grant (Information), linked grant of another subject not
superseded (6008, Warning), catalog reload (Debug), in-code catalog
differs from the stored one (6011, Warning). No subject ID at Information or higher (it can be personal data).

## 6. Multi-app

Today one registration is one app per store (architecture "Later"), and snapshots carry no
bundle ID or package name. Two apps of one host can use the same product ID.

Decision for 0.2: no `AppId`. The path stays additive: `ProductRef` and `StoreGrant` are records,
so an optional `AppId` (null = any app) can come with multi-app support in the core, as a new
column in a host migration (the host owns migrations, 4). A host with two apps today uses
different product IDs, which both stores allow (Q5).

## 7. Stripe (#38) fit check

| Stripe concept | Model |
|---|---|
| Product `prod_…` | `ProductRef.ProductId` |
| Price `price_…` | `ProductRef.PlanId` / `LineItem.PlanId` |
| Subscription `sub_…` with several items | `SubscriptionSnapshot.SubscriptionId`, `LineItems` with per-item `ExpiresAt` (`current_period_end` is per item in current Stripe API versions) |
| One-time payment / Checkout session | `PurchaseSnapshot`, `TransactionId` = `payment_intent` ID, so `StoreKey` = `pi_…`. Rule for #38: refund and dispute events carry `payment_intent`, not the Checkout session ID, so only this key is found again by later events |
| `client_reference_id` / metadata user ID | `AccountToken`. Usually not a UUID: ordinal compare when both tokens are not UUIDs; one UUID and one non-UUID is a mismatch (5.1 step 3) |
| Refund, dispute lost | One-time purchase: `Refunded` → access ends at once. Subscription: a refund or a lost dispute of one invoice does not change the Stripe subscription, so a live subscription stays live; only an ended subscription becomes `Refunded` / `Revoked`. To end access at once, the merchant cancels the subscription (Stripe plan 5.5) |
| Price change on one subscription | Same `SubscriptionId`; no supersede needed |

No change to this plan is needed for #38. The Stripe package must fill `LineItems.PlanId`,
`ObservedAt`, and `TransactionId = payment_intent` for one-time payments.

## 8. Tests

xUnit, no assertion library, `FakeTimeProvider`, synthetic IDs only (`com.example.app`,
`premium_monthly`, `test-token-0001`).

- **Core (PR-A):** mapper tests for `LineItems`, `PlanId`, per-item `ExpiresAt` and `ObservedAt`
  on both stores; a public API test that old construction code (no `LineItems`) still compiles
  and gives an empty list.
- **Catalog:** key validation; duplicates; unknown references; union matching with null and set
  `PlanId`/`OfferId`; `Version` changes on save; stale `expectedVersion` → `false`.
- **Apply rules (table-driven, one row per R1–R9):** missing token on each side; case-different
  UUIDs match; non-UUID ordinal compare; one UUID and one non-UUID → mismatch;
  `RequireAccountToken = false`; environment filter; `ProductIds` fallback; purchase without key.
- **Removal wins (R2a):** a stored `Active` grant, then a `Refunded`, `Revoked` or `Expired`
  snapshot with a missing token, a different token, or a different subject → stored, no access,
  `BindingIssue` set, Warning 6003. The same through `RefreshAsync`. A granting snapshot with the
  same token problems is still rejected. `RefreshAsync` with both tokens null: pass only with
  `RequireAccountToken = false`.
- **Ordering:** older `ObservedAt` → `Stale`; equal → `Stale`; 50 parallel applies with random
  order end with the newest (in-memory and EF stores).
- **Supersede:** a `Pending` new token keeps the old grant; `Pending` then `Active` supersedes
  it (the retry on a later apply); an `Expired` or `OnHold` new token does not supersede;
  pending → cancelled → new paid token (5.1 step 6 scenario); a late old snapshot keeps
  `SupersededBy`; `RefreshAsync` inherits the subject; account mismatch on the linked grant.
- **Read path:** the SQL filter, `StoreGrant.GrantsAccess` and `SubscriptionSnapshot.GrantsAccess`
  agree for every status (one data set, three checks); superseded and expired rows are not
  loaded; the catalog lookup is built once per version; a save clears the cache in the same
  process; every `SubscriptionStatus` and `PurchaseState` value at `now` before, at and
  after `ExpiresAt` / `GracePeriodEndsAt`; `Refunded`/`Revoked` before `ExpiresAt` → no access;
  per-item expiry (Google add-on removed); manual grant window boundaries (`StartsAt` inclusive,
  `EndsAt` exclusive); revoked grant; unknown entitlement key; union of store and manual sources
  and `EndsAt`.
- **Store contract suite:** one abstract test class (`EntitlementStoreContract`) run against
  `InMemoryEntitlementStore` and the EF store on PostgreSQL (Testcontainers). CI `test` runs on
  GitHub-hosted Linux, which has Docker.
- **EF only:** 50 parallel first inserts of one key → one row, no exception; insert race inside
  a host transaction does not abort it; a write inside `Database.CurrentTransaction` rolls back
  with it; the store does not flush the host's tracked changes; times with a non-zero offset are
  stored as UTC; another provider → `StoreConfigurationException`; parallel catalog seeds → one
  row; catalog save with a stale version → `false`.
- **DI:** registrations, options validation, the in-code catalog as a seed.
- Coverage: the same threshold as the other packages in CI.

## 9. AOT, public API, packaging

- `StoreBilling.Entitlements` is added to the `IsAotCompatible` condition in
  `Directory.Build.props`. No reflection; the catalog JSON (EF package only) uses a
  source-generated context.
- `StoreBilling.Entitlements.EntityFrameworkCore` is not marked AOT-compatible. README says so.
- Both new projects get `PublicAPI.Shipped.txt` (empty) and `PublicAPI.Unshipped.txt` (ADR-0004).
  Core additions go to the core `PublicAPI.Unshipped.txt`.
- `EnablePackageValidation` has no baseline for the new packages in their first release; the
  core sets `PackageValidationBaselineVersion = 0.1.0` (already planned for 0.2.0).
- Package tags add `entitlements`. All packages keep one version number (0.2.0).

## 10. Docs and ADR changes

1. (PR-A) ADR-0006 "Entitlements as an optional stateful layer": the core and the store packages
   stay stateless; `StoreBilling.Entitlements*` hold state only through a host-chosen store.
   Amends ADR-0001 (adds a note, does not replace it) and ADR-0003 (allowed dependencies of the
   two new packages). Number checked against `docs/adr/README.md` before the commit.
2. (PR-D) ADR-0007 "EF Core storage as a model in the host's DbContext": options (own DbContext +
   shipped PostgreSQL migrations; model in the host's context; no EF package), decision, EF
   version per TFM, PostgreSQL only (single-statement `ON CONFLICT` writes, UTC times), the
   transaction rule (joins `Database.CurrentTransaction`, never calls `SaveChanges`).
3. (PR-A) `architecture.md`: core model tables get `LineItems`, `PlanId`, `ExpiresAt`,
   `ObservedAt`.
4. (PR-B) `architecture.md`: package diagram; the goals table moves "Grant or revoke access in
   the host app" from non-goals to "optional, in `StoreBilling.Entitlements`"; a section
   "Entitlements" (model, read-time rule, ordering).
5. (PR-C) `host-integration.md`: "Access rules" gets a part "With StoreBilling.Entitlements"
   (`ApplyAsync` in the purchase endpoint, `RefreshAsync` in the worker, reconciliation with
   `ListStoreGrantsToRefreshAsync`, acknowledge after `Applied`). The hand-written rules stay for
   hosts without the package.
6. (PR-C, PR-D) README sections; `CHANGELOG.md` `[Unreleased]` in every PR.

## 11. Risks

| Risk | Mitigation |
|---|---|
| `ObservedAt` is a local clock, not a store version; two hosts with clock skew can store the older of two reads | The window is the skew (seconds); the next refresh or notification corrects it; documented in 5.2 and the host guide |
| An API read and a notification overlap (the store signs the notification while the call is in flight) | `ObservedAt` of an API read is the time before the call (5.2), so the notification wins; with a time after the response, an App Store refund could be `Stale` with no later event to fix it. Left: local clock skew against the store's `signedDate`, same window as above |
| A host builds snapshots by hand without `ObservedAt` | Fallback to `now` at apply time; Debug log; XML docs say to set it |
| Catalog cache shows an old mapping on other instances | 30 s default, configurable; access is still correct for store state, only new mappings are late |
| Read path is two queries per check | Filtered queries load only rows that can give access (partial index, 4); `GetAccessAsync` for many features in one request; a host may cache per request (not across requests, R8) |
| A new purchase that never gets paid leaves `LinkedStoreKey` without a supersede | Correct: the old purchase keeps access until it expires itself |
| PostgreSQL-only SQL in the EF package | Stated in ADR-0007 and the README; a startup check rejects other providers; another provider needs its own `IEntitlementStore` |
| The store writes outside the host's `SaveChanges` | Documented; the writes join `Database.CurrentTransaction`; each write is one statement, so it is atomic alone |
| Purchase tokens stored in the database | Needed for refresh; `ToString()` hides them; logs never contain them; host guide says to treat the table as sensitive |
| EF Core major per TFM conflicts with the host | Lowest major per TFM as the lower bound; NuGet picks the host's higher version; tested on 8 and 10 |
| Public API grows before 1.0 | ADR-0004 tracking; small surface; the store contract is an interface the host can implement |
| Family sharing: the family member's App Store transaction may have no `appAccountToken` | `AccountTokenMissing` by default, so no wrong grant; Q3 |
| A user restores purchases on a second account | `BoundToOtherSubject`; the host decides; Q8 |
| Deleted entitlement still in manual grants | Gives nothing; shown in `UnknownEntitlementKeys` |

## 12. PR split

Each PR builds, passes `lint`, `test`, `content-check` and `security`, and is useful alone.

### PR-A: core additions + ADR-0006

```text
src/StoreBilling/LineItem.cs, SubscriptionSnapshot.cs, PurchaseSnapshot.cs, PublicAPI.Unshipped.txt
src/StoreBilling.GooglePlay/Mapping/GooglePlayMapper.cs, GooglePlayVerifier.cs, Notifications/*
src/StoreBilling.AppStore/Mapping/AppStoreMapper.cs, AppStoreVerifier.cs, Notifications/*
tests/*: mapper and verifier tests
docs/adr/0006-*.md, docs/adr/README.md, docs/architecture.md (10.3), CHANGELOG.md
```

### PR-B: `StoreBilling.Entitlements` — catalog, grants, store, read path, manual grants

```text
src/StoreBilling.Entitlements/ (csproj, catalog, subject, grants, IEntitlementStore,
    InMemory stores, read path, GrantAsync/RevokeGrantAsync, DI, logging, PublicAPI files)
tests/StoreBilling.Entitlements.Tests/ (catalog, read path, manual grants, store contract suite)
StoreBilling.slnx, Directory.Build.props (AOT condition), docs/architecture.md (10.4), CHANGELOG.md
```

### PR-C: apply and refresh rules

```text
src/StoreBilling.Entitlements/ ApplyAsync, RefreshAsync, supersede, options
tests/StoreBilling.Entitlements.Tests/ apply rule table, ordering, supersede
docs/guides/host-integration.md (10.5), README.md, CHANGELOG.md
```

### PR-D: `StoreBilling.Entitlements.EntityFrameworkCore` + ADR-0007

```text
src/StoreBilling.Entitlements.EntityFrameworkCore/ (model builder extension, entities, EF store,
    catalog store, DI, PublicAPI files)
tests/StoreBilling.Entitlements.EntityFrameworkCore.Tests/ (contract suite and EF-only tests on PostgreSQL)
docs/adr/0007-*.md, docs/adr/README.md, README.md, CHANGELOG.md
```

`StoreBilling.Entitlements` has `IsPackable=false` from PR-B until PR-D, so a release tag before
PR-D does not publish it. PR-D removes the property from the entitlements project, makes both new
packages packable, and changes the `release.yml` package count from three to five.

Release 0.2.0 (move PublicAPI entries, CHANGELOG version, tag) is a separate maintainer step after
PR-D, as for 0.1.0.

## 13. Decisions (round 1 review, Q1–Q9 closed)

The reviewer agreed with every recommendation. Additions from the review are in the text.

- **Q1. EF Core package.** In 0.2, PR-D, as a model applied to the host's `DbContext` (no own
  context, no shipped migrations). PostgreSQL only, with the atomic writes of section 4.
- **Q2. Core additions.** `LineItem.PlanId`, `LineItem.ExpiresAt`, `SubscriptionSnapshot.LineItems`,
  `ObservedAt` on both snapshots. `PlanId` is also set on one-time items (Google purchase option),
  so the catalog has one match rule. Additive, minor version (0.2.0); the CHANGELOG states that
  record equality now includes `ObservedAt`.
- **Q3. Family sharing.** No special rule. A transaction without a token gives
  `AccountTokenMissing` for a grant; a snapshot that removes access still lands (5.1 step 0).
- **Q4. Account token input.** An explicit `subjectAccountToken` parameter on `ApplyAsync`.
- **Q5. Multi-app.** Deferred (section 6).
- **Q6. In-code catalog with a database catalog.** The in-code catalog is a seed only for an empty
  database. When it differs from the stored catalog, a Warning is logged (event 6011).
- **Q7. Subject shape.** `(Type, Id)`, default type `"user"`.
- **Q8. Purchase on a second account.** Out of scope for 0.2; `BoundToOtherSubject` is returned
  and the host decides.
- **Q9. Catalog cache.** 30 seconds (option), in the singleton `EntitlementCatalogCache` (5.3).
