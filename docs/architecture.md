# Architecture

StoreBilling is a server-side .NET SDK for App Store, Google Play, Stripe and Paddle (web) purchases. It
answers three questions for a backend:

1. "Is this purchase real, and what is its state now?" (`ISubscriptionVerifier`)
2. "What does this store notification mean?" (store-specific notification parsers)
3. "Tell the store that I granted access." (`AcknowledgeAsync`, Google Play)

The core and the store packages do not store anything and do not decide who gets access.
Storage, deduplication and ordering of notifications, and business rules belong to the host
application. The optional package `StoreBilling.Entitlements` answers a fourth question,
"Does this subject have this feature now?", and keeps state only in a store that the host
selects (ADR-0006, section "Entitlements").

## Goals and non-goals

| Goals (0.x) | Non-goals |
|---|---|
| Verify that data really comes from Apple, Google, Stripe or Paddle | Persist purchases or users in the core or the store packages |
| Read subscription state from the store APIs | Access rules in the core or the store packages |
| Read one-time (non-consumable) purchases | Consumables, consumption info, refund requests (after 1.0) |
| Map every store to one store-neutral model | StoreKit 1 receipts (`verifyReceipt`, deprecated by Apple) |
| Parse store server notifications | Client-side (device) purchase flows; creating Stripe or Paddle sessions, transactions, prices or refunds (the library only reads); payment providers other than Stripe and Paddle |
| Acknowledge Google Play purchases | More than one app per registration (planned, see "Later") |
| Grant or revoke access in the host app: optional, in `StoreBilling.Entitlements` | Consumables and quantities in entitlements, a ready-made reconciliation job |

## Packages

```text
                 host application (storage, entitlements, deduplication)
          ISubscriptionVerifier · IAppStoreNotificationParser · IGooglePlayNotificationParser
┌──────────────────────┴───────────────────────────────────────────┐
│ StoreBilling — no package dependencies                           │
│  SubscriptionSnapshot · PurchaseSnapshot · StoreNotification     │
│  SubscriptionStatus · PurchaseState · NotificationKind           │
│  PurchaseProof · Store · StoreEnvironment · exceptions           │
│  CompositeSubscriptionVerifier (dispatches on PurchaseProof.Store)│
└────────────┬─────────────────────────────────────┬───────────────┘
┌────────────┴──────────────────────┐ ┌────────────┴──────────────────────┐
│ StoreBilling.AppStore             │ │ StoreBilling.GooglePlay           │
│ deps: Microsoft.Extensions.Http,  │ │ deps: Microsoft.Extensions.Http,  │
│ .Options, .Logging.Abstractions   │ │ .Options, .Logging.Abstractions,  │
│ (JWS, X.509, ES256: base library) │ │ Google.Apis.Auth (ADR-0005)       │
└───────────────────────────────────┘ └───────────────────────────────────┘
┌───────────────────────────────────┐
│ StoreBilling.Stripe               │
│ deps: Microsoft.Extensions.Http,  │
│ .Options, .Logging.Abstractions   │
│ (own REST client, HMAC: ADR-0008) │
└───────────────────────────────────┘
┌───────────────────────────────────┐
│ StoreBilling.Paddle               │
│ deps: Microsoft.Extensions.Http,  │
│ .Options, .Logging.Abstractions   │
│ (own REST client, HMAC: ADR-0011) │
└───────────────────────────────────┘

         optional, stateful through a host-selected store (ADR-0006)
┌──────────────────────────────────────────────────────────────────┐
│ StoreBilling.Entitlements — deps: StoreBilling, Microsoft.       │
│ Extensions.Options, .Logging.Abstractions; no store package      │
│  EntitlementCatalog · IEntitlementStore · IEntitlementService    │
│  InMemoryEntitlementStore · InMemoryEntitlementCatalogStore      │
└────────────────────────────────┬─────────────────────────────────┘
┌────────────────────────────────┴─────────────────────────────────┐
│ StoreBilling.Entitlements.EntityFrameworkCore — deps:            │
│ Microsoft.EntityFrameworkCore.Relational (8.0.x / 10.0.x);       │
│ no provider; model in the host's DbContext (ADR-0007, ADR-0009)  │
│  EntityFrameworkEntitlementStore (abstract) · internal dialect   │
│  EntityFrameworkEntitlementCatalogStore (abstract)               │
└────────────────────────────────┬─────────────────────────────────┘
┌────────────────────────────────┴─────────────────────────────────┐
│ ….EntityFrameworkCore.PostgreSql · .SqlServer · .Sqlite — deps:  │
│ the core of the same version only; the host brings the provider  │
│  ApplyStoreBillingEntitlementsFor<Db> · <Db>EntitlementStore     │
│  <Db>EntitlementCatalogStore · Use<Db>Store<TContext>            │
└──────────────────────────────────────────────────────────────────┘
```

`StoreBilling.AspNetCore` (ready-made notification endpoints) comes after 0.1.0.

## Layers inside a store package

Every layer is public, so advanced users can skip the facade.

| # | Layer | App Store | Google Play | Stripe |
|---|---|---|---|---|
| 1 | Raw models (own records, `System.Text.Json` source-generated) | `JwsTransaction`, `JwsRenewalInfo`, `NotificationPayload` | `SubscriptionPurchaseV2` with `lineItems`, `ProductPurchaseV2` with `productLineItem`, `DeveloperNotification` | `StripeSubscription` with `items`, `StripeCheckoutSession`, `StripePaymentIntent`, `StripeCharge`, `StripeDispute`, `StripeList<T>`, `StripeEvent` |
| 2 | Verification | `SignedDataVerifier`: JWS `x5c` chain to the bundled Apple Root CA G3, OID checks, ES256 signature, bundle ID, environment, optional online revocation check | `PushTokenVerifier`: Pub/Sub push OIDC token (issuer, audience, service account email); package name check | `StripeWebhookVerifier`: `Stripe-Signature` HMAC-SHA256, timestamp window, key mode |
| 3 | Store API client (`IHttpClientFactory`) | `AppStoreServerApiClient`: JWT ES256 auth; Production and Sandbox base URLs | `PlayDeveloperApiClient`: REST calls to `purchases.subscriptionsv2.get`, `purchases.productsv2.getproductpurchasev2`, `purchases.subscriptions.acknowledge`, `purchases.products.acknowledge`, `purchases.voidedpurchases.list` (ADR-0005) | `StripeApiClient`: GET only, `Bearer` key (restricted read-only key recommended), `Stripe-Version` pinned to `StripeApiVersion.Default` (ADR-0008) |
| 4 | Mapping | `AppStoreMapper` → snapshots, `AppStoreNotification` | `GooglePlayMapper` → snapshots, `GooglePlayNotification` | `StripeMapper` → snapshots |
| 5 | Facade | `AppStoreVerifier` : `IStoreVerifier`; `AppStoreNotificationParser` | `GooglePlayVerifier` : `IStoreVerifier`; `GooglePlayNotificationParser` | `StripeVerifier` : `IStoreVerifier` (plus `ListSubscriptionsAsync`); `StripeNotificationParser` |

`IStoreVerifier : ISubscriptionVerifier` adds the `Store` property. The composite takes
`IEnumerable<IStoreVerifier>` and sends each proof to the verifier of its store.

## Core model

```csharp
public sealed record PurchaseProof(Store Store, string ProductId, string Token);
// App Store: Token = signed transaction (JWS) or transaction ID. Google Play: purchase token.

public interface ISubscriptionVerifier          // implemented per store and by the composite
{
    Task<SubscriptionSnapshot> VerifySubscriptionAsync(PurchaseProof proof, CancellationToken ct = default);
    Task<PurchaseSnapshot> VerifyPurchaseAsync(PurchaseProof proof, CancellationToken ct = default);
    Task AcknowledgeAsync(PurchaseProof proof, CancellationToken ct = default); // no-op on App Store
}

public interface IAppStoreNotificationParser
{
    Task<AppStoreNotification> ParseAsync(string signedPayload, CancellationToken ct = default);
}

public interface IGooglePlayNotificationParser
{
    // Push subscription: body + the Authorization header (OIDC token is verified).
    Task<GooglePlayNotification> ParsePushAsync(ReadOnlyMemory<byte> body, string? authorizationHeader,
        CancellationToken ct = default);
    // Pull subscription: the decoded message data (the notification JSON) that the host received
    // from Pub/Sub (no OIDC token).
    Task<GooglePlayNotification> ParseMessageAsync(string messageId, ReadOnlyMemory<byte> data,
        DateTimeOffset publishTime, CancellationToken ct = default);
}
```

### SubscriptionSnapshot

| Field | App Store source | Google Play source | Stripe source |
|---|---|---|---|
| `Store`, `Environment` | `environment` | test purchase flag | `livemode` (the key mode must match) |
| `SubscriptionId` | `originalTransactionId` | purchase token | `id` (`sub_…`) |
| `LatestTransactionId` | `transactionId` | `latestSuccessfulOrderId` of the line item with the latest expiry (`latestOrderId` is not in the schema any more) | `latest_invoice.id` (`in_…`) |
| `LinkedPurchaseToken` | — | `linkedPurchaseToken` (upgrade, downgrade, resubscribe) | — (a price change keeps the subscription) |
| `ProductIds` (list) | `productId` | `lineItems[].productId` | distinct `items.data[].price.product` |
| `LineItems` (list of `LineItem`) | one item: `productId`, `offerIdentifier` → `OfferId` | `lineItems[]`: `productId`, `offerDetails.basePlanId` → `PlanId`, `offerDetails.offerId` → `OfferId`, `expiryTime` → `ExpiresAt` | `items.data[]`: `price.product` → `ProductId`, `price.id` → `PlanId`, `quantity`, item `current_period_end` → `ExpiresAt` |
| `Status` | renewal info + transaction | `subscriptionState` | `status`; `past_due` → `GracePeriod` while `latest_invoice.next_payment_attempt` is set, else `OnHold` (always for `send_invoice`) |
| `StartedAt`, `ExpiresAt`, `GracePeriodEndsAt` | `originalPurchaseDate`, `expiresDate`, `gracePeriodExpiresDate` | `startTime`, latest `lineItems[].expiryTime`, `expiryTime` during the grace period (Google extends it) | `start_date`; `ended_at`, else the latest item `current_period_end` (the later `trial_end` for `trialing`); `next_payment_attempt` |
| `AutoRenews`, `RenewalProductId` | `autoRenewStatus`, `autoRenewProductId` | `autoRenewingPlan` | `false` for `cancel_at_period_end`, `cancel_at` or an ended status; — |
| `OfferType` | `offerType` (intro, promotional, offer code, win-back, retention) | offer phase of the line item | `trialing` → introductory; `discounts` → promotional |
| `Price`, `Currency` | `price`, `currency` | `autoRenewingPlan.recurringPrice` of the line item (none for prepaid) | one item only: `unit_amount × quantity` in major units (Stripe zero-decimal currencies) |
| `AccountToken` | `appAccountToken` | `externalAccountIdentifiers.obfuscatedExternalAccountId` | metadata `AccountTokenMetadataKey`, else the Checkout Session `client_reference_id` |
| `Ownership` | `inAppOwnershipType` (purchased, family shared, assigned) | purchased | purchased |
| `IsAcknowledged` | always `true` | `acknowledgementState` | always `true` |
| `RevocationReason` | `revocationReason` | set only by the notification parser for a revoke or a refund: `Other` for a developer or system cancellation, else `Unknown` | set only by `GetEventAsync` for an ended subscription: `Other` after a full refund, `Unknown` after a lost dispute; else `None` |
| `ObservedAt` | clock time before the API call that returns the state; `signedDate` of the notification | clock time before the API call (also when the notification parser reads the state) | clock time before the subscription request |

`SubscriptionStatus`: `Pending`, `Active`, `GracePeriod`, `OnHold` (billing retry, no access),
`Paused`, `Expired`, `Revoked`, `Refunded`, `Unknown`. "Canceled but still active" is `Active`
with `AutoRenews = false`. `GrantsAccess(now)` is `true` for `Active` before `ExpiresAt` and for
`GracePeriod` before `GracePeriodEndsAt`.

### PurchaseSnapshot

| Field | App Store source | Google Play source (`productsv2`) | Stripe source |
|---|---|---|---|
| `Store`, `Environment` | `environment` | `testPurchaseContext` | `livemode` (the key mode must match) |
| `TransactionId` | `transactionId` | `orderId` (may be empty) | PaymentIntent `id` (`pi_…`); the session `id` only for a session with nothing to pay |
| `PurchaseToken` | — | the token the app sent | — (so the entitlements key is the `pi_…` ID) |
| `LineItems` (list of `ProductId`, `Quantity`, `PurchaseOptionId`, `PlanId`, `OfferId`, `ExpiresAt`) | one item: `productId`, `quantity` | `productLineItem[]` with `productOfferDetails`; `PlanId` = `purchaseOptionId` | Checkout Session `line_items` (`price.product`, `price.id` → `PlanId`, `quantity`); a bare PaymentIntent: metadata `product_id` / `price_id` |
| `State` (`Pending`, `Purchased`, `Canceled`, `Refunded`, `Unknown`) | `revocationDate` → `Refunded` (`Canceled` for `FAMILY_REVOKE`) | `purchaseStateContext.purchaseState` | PaymentIntent `status`; `succeeded` with a full refund of `latest_charge` or a lost dispute → `Refunded` |
| `PurchasedAt` | `purchaseDate` | `purchaseCompletionTime` | `latest_charge.created` |
| `AccountToken` | `appAccountToken` | `obfuscatedExternalAccountId` | metadata `AccountTokenMetadataKey`, else the session `client_reference_id` |
| `Ownership` | `inAppOwnershipType` | purchased | purchased |
| `IsAcknowledged` | always `true` | `acknowledgementState` | always `true` |
| `ObservedAt` | clock time before the API call that returns the state; `signedDate` of the notification | clock time before the API call (also when the notification parser reads the state) | clock time before the PaymentIntent request |

### Notifications

`StoreNotification` is an abstract record with `Store`, `NotificationId` (Apple
`notificationUUID`, Pub/Sub `messageId`), `Kind`, `RawType`, `RawSubtype`, `SentAt`,
`Environment`. Derived types carry the typed store payload:

- `AppStoreNotification`: the decoded payload, plus `Subscription` or `Purchase` mapped from the
  signed transaction and renewal info inside it.
- `GooglePlayNotification`: package name, purchase token, product ID and the RTDN payload. Google
  notifications carry no state. With `GooglePlayOptions.ResolveState = true` (default) the parser
  calls the Developer API and fills `Subscription` or `Purchase`; otherwise the host calls
  `VerifySubscriptionAsync` with the token.

`NotificationKind` covers every Apple `notificationType`/`subtype` and every documented Google
RTDN code (subscription 1–13 and 17–22; one-time product 1–2; voided purchase; pending refund
review), plus `Test` and `Unknown`. Google-only kinds: `SubscriptionOnHold`, `SubscriptionPaused`,
`SubscriptionPauseScheduleChanged`, `SubscriptionPendingPurchaseCanceled`, `PurchaseCanceled` and
`RefundReviewRequested`.

Google keeps the state `EXPIRED` after a revoke or a refund. The parser therefore reads the fresh
state and, only when it is `EXPIRED`, sets `Status = Revoked` for RTDN 12 and `Status = Refunded` for
a voided full refund of a subscription. A voided notification is per order: a refund of one renewal
without a revoke leaves the subscription live, so a live state is kept. `VerifySubscriptionAsync`
returns `Expired` for a revoked or refunded subscription.

- `StripeNotification`: event ID, object type and ID, payload API version, and the subscription
  (`sub_…`) or PaymentIntent (`pi_…`) ID. `Parse` verifies the `Stripe-Signature` header and reads
  only IDs and stable keys, with no API call, so the webhook endpoint answers 2xx after its inbox
  write. The worker calls `GetEventAsync(eventId)`: it reads the event from the API, then the fresh
  state through `StripeVerifier` into `Subscription` or `Purchase`. A refund or a dispute
  (`charge.refunded`, `refund.failed`, `charge.dispute.*`) finds the owner of the PaymentIntent:
  its Checkout Session, else its invoice payment (`GET /v1/invoice_payments`, because API version
  `2025-03-31.basil` removed `invoice` from charges and PaymentIntents) and the subscription of that
  invoice, else the payment alone. `ListEventsAsync` recovers events (30 days back), IDs only.

Stripe refunds and disputes follow the Google rule. A one-time payment is `Refunded` after a full
refund or a lost dispute. A refund or a lost dispute of one subscription invoice keeps a live
subscription live; only an ended subscription (`canceled`, `incomplete_expired`) becomes
`Refunded` (`RevocationReason.Other`, full refund) or `Revoked` (`RevocationReason.Unknown`, lost
dispute). To end access at once, the merchant cancels the subscription in Stripe. A
`payment_intent.*` event of a subscription invoice gives the subscription, not a purchase. When the
invoice lookup is not available (a non-transient error, for example a key without invoice read
access), log event 4002 is written and the notification has the payment state but no subscription
snapshot. `NotificationKind.SubscriptionUpdated`
is the Stripe kind for a subscription change without a more exact kind.

New store values map to `Unknown` with the raw strings preserved, so hosts never break on new
store events. Hosts must use a `default` branch in `switch` statements on library enums.

## Entitlements

`StoreBilling.Entitlements` is optional. It depends on the core, not on a store package, so a new
`Store` value needs no change in it.

Model:

| Type | Meaning |
|---|---|
| `EntitlementSubject(Type, Id)` | Who holds access; default type `user` |
| `FeatureDefinition`, `EntitlementDefinition` | A feature key (`offline_maps`); an entitlement key (`premium`) with its feature keys. Keys: `^[a-z0-9][a-z0-9._-]{0,63}$` |
| `ProductRef`, `ProductMapping` | A store product, with an optional plan (Google base plan or purchase option) and offer, mapped to entitlement keys. `null` plan or offer matches any value; matching is a union |
| `EntitlementCatalog` | Immutable and validated (`StoreConfigurationException`); `Version` changes on every save |
| `StoreGrant` | One store subscription or purchase bound to one subject, unique on (`Store`, `StoreKey`); keeps line items, not entitlement keys |
| `ManualGrant` | An entitlement given by hand for a window (`StartsAt` inclusive, `EndsAt` exclusive), with who and why; revoked once |
| `IEntitlementStore`, `IEntitlementCatalogStore` | Storage contracts; in-memory implementations ship in the package (one instance only, data lost on restart) |
| `SubscriptionChain`, `SubscriptionEvent`, `ISubscriptionEventQueries` | The subscription event history (ADR-0010): one chain for each subscription of one subject and append-only events, recorded by `IEntitlementStore.ApplyStoreGrantAsync` from the difference between the stored grant and the newer snapshot. Optional queries; both shipped stores implement them |
| `ISubscriptionStatisticsQueries` | Optional dashboard counts over the grants and the event history: active subscriptions by store, and the counts of one UTC interval or of each local day. Counting rules are in `StatisticsMath` (shared); the in-memory store runs them over its dictionaries, the EF Core stores read projected rows by UTC bounds (no SQL time zone function) and count in memory, except the active-at-start and churn counts, which are SQL `EXISTS` queries |
| `IEntitlementAdminQueries`, `ObservedProduct` | Optional queries over all subjects for an admin tool: the products in the store grants, and the number of subjects with a manual grant of a key or with access through a set of products. Both shipped stores implement it |

Read-time rule (`GetAccessAsync`, `HasFeatureAsync`, `HasEntitlementAsync`):

1. The catalog comes from `EntitlementCatalogCache` (singleton): kept for `CatalogCacheDuration`
   (30 s). A load with the same version keeps the loaded instance, so its lookups are built once
   for each version. A save through a catalog store calls `Invalidate()`, so this process sees it at
   once; other instances see it after the cache duration.
2. `ListActiveGrantsAsync(subject, now)` loads only rows that can give access (not superseded;
   `Active` before `ExpiresAt`, `GracePeriod` before `GracePeriodEndsAt`, or a `Purchased`
   purchase; manual grants not revoked and in their window). The service checks each row again with
   the same rule. The rule agrees with `SubscriptionSnapshot.GrantsAccess`; a test pins this.
3. Each item of an active store grant gives the catalog entitlements of the item, unless the item
   ended (`LineItem.ExpiresAt`) outside a grace period. Each active manual grant gives its key; a key
   that is not in the catalog gives nothing and is listed in `UnknownEntitlementKeys`.
4. Features are the union over the active entitlements. `EndsAt` of an entitlement is the latest
   end of its sources (`null` if a source has no end).
5. Only the catalog is cached; an access result is never written or cached. The catalog is applied
   at read time, so a new mapping takes effect for old purchases.

Ordering: a store keeps the newest snapshot of a grant. `UpsertStoreGrantAsync` is one atomic
compare-and-set on (`Store`, `StoreKey`): it writes only when the new `ObservedAt` is greater, never
changes `Subject` or `SupersededBy`, and returns `BoundToOtherSubject` for a grant of another subject.

Apply rules (`ApplyAsync` with a subject and its account token, `RefreshAsync` with the subject of
the stored or linked grant): a snapshot that removes access from a stored grant always lands under
the stored owner, and a failed binding check is only reported (`BindingIssue`). A snapshot that
grants needs an accepted environment, a matching account token (UUIDs as UUIDs, else ordinal) and no
other owner. A Google Play replacement supersedes the linked purchase only once it gives access,
and only when the linked grant has the same subject as the new grant: the same "no write for
another owner" rule as the upsert. A link to a grant of another subject (two app accounts on one
store account) is skipped with log event 6008 (Warning, no token or subject in the message); the
old grant then ends through its own snapshots (cancel, expiry, refund).
Details: [host integration guide](guides/host-integration.md#with-storebillingentitlements).

```csharp
services.AddStoreBilling()
    .AddEntitlements(e => e
        .AddFeature("offline_maps")
        .AddFeature("no_ads")
        .AddEntitlement("premium", "offline_maps", "no_ads")
        .MapProduct(Store.AppStore, "premium_monthly", "premium")
        .MapProduct(new ProductRef { Store = Store.GooglePlay, ProductId = "premium", PlanId = "monthly" }, "premium")
        .UseInMemoryStore());
```

`IEntitlementService` is scoped. Without `UseInMemoryStore()` or an EF Core `Use…Store` method, the
host registers its own `IEntitlementStore`, and the in-code catalog is a read-only
`IEntitlementCatalogProvider`. Log events 6001–6011 never contain a token, an account token or a
subject identifier.

Admin calls: `RevokeGrantAsync(subject, grantId, …)` revokes a manual grant only when it belongs to
the subject (it reads the grant with `IEntitlementStore.FindManualGrantAsync` first; the subject of
a manual grant never changes, so no transaction is necessary). `ManualGrantRequest.MaxReasonLength`
(500) is the limit of a grant reason and a revoke reason. Both `Use…Store` methods register
`IEntitlementAdminQueries` (scoped) as the registered `IEntitlementStore`; when a host store
registered first does not implement it, `GetService<IEntitlementAdminQueries>()` returns `null`.

Interface growth (ADR-0004): a new `IEntitlementStore` member has a default body, so a host store
compiles without a change (`FindManualGrantAsync` pages `ListManualGrantsAsync`; the shipped stores
use one query). A query that has no correct default body goes into an optional interface, such as
`IEntitlementAdminQueries`.

### EF Core store (ADR-0007, ADR-0009)

`StoreBilling.Entitlements.EntityFrameworkCore` is provider-neutral. A provider package adds one
database: `.PostgreSql`, `.SqlServer` (SQL Server 2019+, Azure SQL Database) or `.Sqlite`. The
host calls `modelBuilder.ApplyStoreBillingEntitlementsFor<Db>(…)` in its own `DbContext` and owns
the migrations. `Use<Db>Store<TContext>(seedCatalogIfEmpty)` registers both stores scoped over that
context.

The provider packages plug in through the internal abstract class `EntitlementsDialect` of the
core (`InternalsVisibleTo`). The public store classes of the core are abstract with a
`private protected` constructor, and each provider package has sealed subclasses. A dialect gives
the model settings (time converter, text collation and key lengths, JSON column), the SQL that
LINQ cannot express, and how that SQL runs. A store checks the provider name and that the model
came from the same dialect. A provider package depends on the core with an exact version
(`[x.y.z]`, `ExactProjectReferenceVersions` in `Directory.Build.targets`).

| Table | Content |
|---|---|
| `store_grants` | One row for each `StoreGrant`; line items as JSON (`items`); unique `(store, store_key)`; indexes on the subject, the subject `WHERE superseded_by IS NULL` (read path) and `(expires_at, observed_at)` (reconciliation) |
| `manual_grants` | One row for each `ManualGrant`; index on the subject |
| `catalog` | One row (`id = 1`): `version` and the definitions as JSON |
| `subscription_chains` | One row for each `SubscriptionChain`; unique `(store, chain_id)` (the lock key); indexes on `started_at` and `ended_at` |
| `subscription_events` | One row for each `SubscriptionEvent`; `chain_row_id` is the `id` of its chain row; unique `(chain_row_id, type, occurred_at)` (a redelivery inserts nothing); index on `(type, occurred_at)` |

| Write | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|
| Store grant compare-and-set | `INSERT … ON CONFLICT … DO UPDATE … WHERE … RETURNING (xmax = 0)` | batch: `INSERT` in `TRY`; on a duplicate key (2601, 2627) the conditional `UPDATE`; result in an output parameter | `INSERT … ON CONFLICT … DO UPDATE … WHERE … RETURNING (id = new id)` |
| Manual grant, catalog seed | `INSERT … ON CONFLICT DO NOTHING` | `INSERT` in `TRY`, duplicate caught | `INSERT … ON CONFLICT DO NOTHING` |
| Subject deletion | one statement (writable CTE) | batch with its own transaction when `@@TRANCOUNT = 0` (`XACT_ABORT ON`); grants deleted through the unique key | two statements in a transaction of the store when the host has none |
| Subscription grant with history (one transaction: the host's, else the store's) | chain row `INSERT … ON CONFLICT DO NOTHING`, `SELECT … FOR UPDATE`, the compare-and-set, events `INSERT … ON CONFLICT DO NOTHING`, chain `UPDATE` | the same with an insert in `TRY` and `SELECT … WITH (UPDLOCK, HOLDLOCK, ROWLOCK)` | the same without a row lock; the store's transaction is `BEGIN IMMEDIATE` |
| Supersede, revoke, catalog save | conditional `UPDATE` (LINQ `ExecuteUpdate`) | the same | the same |

SQL Server batches set `XACT_ABORT OFF` for their own scope, so a caught duplicate does not end the
host's transaction. The SQL Server statements that find store grants by `(store, store_key)` (the
conditional update, its existence check and the deletion) seek only the unique index (`FORCESEEK`):
an insert writes the subject index before the unique index, so a seek on the subject index would
lock entries in the other order and deadlock. The deletion also takes `XLOCK` on the unique index
entry: under locking READ COMMITTED, a reader holds S on that entry while it reads the row, and a
deletion with U on the entry and X on the row could not convert U to X. Outside a host transaction, a batch that SQL Server ends as a deadlock victim
(1205) runs again, at most 5 times. The SQL is built from the EF model with all values as
parameters. The stores never call `SaveChanges`; their statements join
`Database.CurrentTransaction`. Reads are not tracked. Times are UTC with microsecond precision. The
entity types are internal. A store key, subject type or subject ID that ends with a space is
rejected on every database.

The admin queries read the line items with the JSON functions of the database
(`jsonb_array_elements`, `OPENJSON … WITH` with a binary collation, `json_each`): the observed
products are one `GROUP BY` over all store grants, and the store grant count is
`count(DISTINCT subject)` with the access rule of the read path. No index covers them; they are for
an admin tool, not for a request path.

Event 6011 (Warning, log category
`StoreBilling.Entitlements.EntityFrameworkCore.EntityFrameworkEntitlementCatalogStore`): with
`seedCatalogIfEmpty: true`, a stored catalog with other definitions than the in-code catalog. It is
written once for each stored version and seed version in a process. A host that edits the catalog
at run time and keeps the seed for an empty database gets it after each edit; 6011 is the only
event of that category, so a log filter on the category hides it.

## Dependency injection

```csharp
services.AddStoreBilling()
    .AddAppStore(o =>
    {
        o.BundleId = "com.example.app";
        o.AppAppleId = 1234567890;                     // required for Production
        o.IssuerId = "...";
        o.KeyId = "...";
        o.PrivateKeyPem = configuration["AppStore:PrivateKey"];
        o.AcceptedEnvironments = StoreEnvironments.Production | StoreEnvironments.Sandbox;
    })
    .AddGooglePlay(o =>
    {
        o.PackageName = "com.example.app";
        o.ServiceAccountJson = configuration["GooglePlay:ServiceAccount"];
        o.PushAudience = "https://example.com/notifications/google-play";
        o.PushServiceAccountEmail = "pubsub-push@example.iam.gserviceaccount.com";
    })
    .AddStripe(o =>
    {
        o.SecretKey = configuration["Stripe:RestrictedKey"];  // rk_live_/rk_test_; the key mode is the environment
        o.WebhookSecrets.Add(configuration["Stripe:WebhookSecret"]);
    });
```

- `ISubscriptionVerifier` resolves to `CompositeSubscriptionVerifier`, which dispatches on
  `PurchaseProof.Store`. Store verifiers are also registered as keyed services (`Store.AppStore`,
  `Store.GooglePlay`, `Store.Stripe`).
- Each `Add…` returns the builder, so the calls chain. It takes an optional
  `Action<IHttpClientBuilder>`, so the host can add retries and change the timeout (default 30 s).
  The library does not retry.
- Options are validated on start (`ValidateOnStart`).

## Environments (App Store)

- `AcceptedEnvironments` defaults to Production and Sandbox, because App Review uses Sandbox
  against a production backend.
- The Production and Sandbox base URLs are options (`ProductionBaseUrl`, `SandboxBaseUrl`). The
  defaults are the current Apple hosts.
- When the proof is a JWS, the library reads `environment` from it and calls that base URL.
  Only a bare transaction ID uses "Production, then Sandbox on 404".
- `Xcode` and `LocalTesting` data does not chain to Apple Root CA G3 and is rejected.

## Environments (Stripe)

- The key mode is the environment: `sk_live_`/`rk_live_` → Production, `sk_test_`/`rk_test_` →
  Sandbox. There is no `AcceptedEnvironments` option, because a live key cannot read test objects.
- A webhook event or an API object whose `livemode` differs from the key mode is rejected with
  `EnvironmentNotAccepted`. Connect events (with `account`) are rejected.

## Cross-cutting decisions

| Topic | Decision | ADR |
|---|---|---|
| State | Core and store packages: stateless; only in-memory caches of certificates, Google keys and Google access tokens (no App Store JWT cache; a new JWT for each request) | [0001](adr/0001-stateless-library.md) |
| Errors | `StoreBillingException` hierarchy; expected business states never throw | [0002](adr/0002-errors-as-exceptions.md) |
| Dependencies | Core: `Microsoft.Extensions.DependencyInjection.Abstractions` only; store packages: `Microsoft.Extensions.*` + one store dependency at most | [0003](adr/0003-dependency-policy.md) |
| Entitlements | Optional stateful packages; the core and the store packages stay stateless | [0006](adr/0006-entitlements-optional-stateful-layer.md) |
| Public API | `PublicApiAnalyzers`, SemVer, breaks in `CHANGELOG.md` | [0004](adr/0004-public-api-tracking.md) |
| Google Play API access | Own REST client + `Google.Apis.Auth` instead of the generated client | [0005](adr/0005-google-play-rest-client.md) |
| Stripe API access | Own read-only REST client and webhook HMAC instead of `Stripe.net`; `Stripe-Version` pinned per request | [0008](adr/0008-stripe-rest-client.md) |
| Paddle API access | Own read-only REST client and webhook HMAC instead of a Paddle SDK; one environment (live or sandbox) for each registration | [0011](adr/0011-paddle-provider.md) |
| Time | `TimeProvider` injected everywhere a clock is read, except the OIDC token time check inside `Google.Apis.Auth` (its clock is internal) | — |
| JSON | `System.Text.Json` with source generators | — |
| Logging | `ILogger` with event IDs; no tokens, payloads, keys or receipts in logs or exception messages | — |
| Targets | `net8.0` and `net10.0`. App Store, core and entitlements packages are trimming and AOT friendly; Google Play is not while it depends on `Google.Apis.Auth` | — |

## Security

- **User binding.** The library is stateless, so it cannot stop a client from sending another
  user's valid purchase. Hosts must: set `appAccountToken` (Apple) and
  `obfuscatedExternalAccountId` (Google) on the device, compare `AccountToken` with the current
  user, and keep `SubscriptionId` unique per user.
- **Signatures.** Data is accepted only if the chain, signature, bundle ID or package name, and
  environment match the options. Apple root certificates are embedded; a host can replace them.
- **Chain validation time.** With online checks off, the chain is validated at the payload's
  `signedDate` (as Apple's own libraries do); with online checks on, at the current time with an
  OCSP check. If the OCSP responder cannot be reached, verification fails with a transient
  `StoreApiException` (fail closed).
- **Clock skew.** 60 seconds tolerance for OIDC tokens; Apple API JWTs are issued for 5 minutes.
- **Stripe webhooks.** HMAC-SHA256 over `{t}.{raw body}` with each configured `whsec_…` secret,
  any matching `v1`, constant-time compare; the timestamp window (5 minutes by default, at most 1
  hour) is checked after the signature; bodies over 1 MiB are rejected. The worker reads the event
  again from the API with the key, so it needs no signature. The key, the secrets, the signature
  header, URIs, metadata and `client_reference_id` are never logged. On Stripe, the account token
  from metadata wins over a different `client_reference_id` (a Payment Link URL can set it).
- **Google push.** Accepted only with a valid OIDC token for `PushAudience` and
  `PushServiceAccountEmail`, and only for the configured package name.
- **Ordering and replay.** Notifications can arrive late, twice or out of order. Hosts deduplicate
  on `NotificationId` and compare `SentAt` (or fetch fresh state) before they change an
  entitlement.
- **Acknowledgement.** Google refunds purchases that are not acknowledged within 3 days. Hosts call
  `AcknowledgeAsync` after they grant access. On Google Play it reads the purchase first, so it is
  idempotent. The proof does not say the kind of purchase, so it reads a subscription first and a
  one-time purchase after a non-transient 4xx. `GooglePlayVerifier.AcknowledgeSubscriptionAsync`
  and `AcknowledgePurchaseAsync` skip that probe. A pending purchase throws
  `InvalidOperationException`.

## Testing

- A test certificate authority in the test project signs synthetic JWS payloads; tests replace the
  root certificates through options.
- A fake `HttpMessageHandler` returns recorded-shape responses for the store APIs.
- Stripe tests sign synthetic webhooks with a random `whsec_…` secret per test and use synthetic
  IDs in the real shapes (`sub_1…`, `pi_3…`, `cs_test_…`); no real keys or data.
- `TimeProvider` fakes control expiry, grace periods and certificate validity.
- Public test vectors from Apple's MIT-licensed server libraries may be used with attribution
  after a license check.

## Later (after 0.1.0)

- `StoreBilling.AspNetCore`: `MapAppStoreNotifications()`, `MapGooglePlayNotifications()`.
- More than one app per registration (named options keyed by bundle ID or package name).
