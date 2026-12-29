# Changelog

All notable changes are listed here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/).

## [Unreleased]

### Deprecated

- `IEntitlementService.RevokeGrantAsync(Guid, string, string?, CancellationToken)` is `[Obsolete]`. Use the
  overload with `EntitlementSubject`, which checks the owner of the grant. Removed in 2.0. No behavior change.
- `IEntitlementStore.UpsertStoreGrantAsync` is `[Obsolete]`. Use `ApplyStoreGrantAsync`. Removed in 2.0, where
  `ApplyStoreGrantAsync` is the required member. No behavior change.
- The default body of `IEntitlementStore.FindManualGrantAsync` reads the full manual grant history in pages, so its
  cost grows with the history. It is removed in 2.0, and the member becomes abstract. Override it in a host store, as
  the shipped stores do. The member has no `[Obsolete]` attribute, because the member stays. The XML documentation
  has the remark.

### Changed

- Package validation now compares every package, `StoreBilling.Paddle` too, with the 1.2.0 release. The
  Paddle API lines moved to `PublicAPI.Shipped.txt`. A local pack without `-p:Version` now uses the baseline version.

### Fixed

- `JwsReader` maps a base64url `FormatException` to `SignatureVerificationException` with
  `MalformedData`, so one malformed notification cannot break a history read.

### Added

- ADR-0012: the compatibility policy of 1.x (public API, entitlement store contract, wire and
  storage contracts, enum growth, dependency floors, deprecation). The public API does not change.

## [1.2.0] - 2026-12-24

### Added

- `Store.Paddle`, appended at the end of `Store`, so the existing numeric values do not change. A
  `switch` on `Store` without a `default` branch gets a compiler warning (CS8509/CS8524) after
  the update; add a `default` branch.
- `PurchaseProof.Token` docs: the Paddle token forms (`sub_…`, `txn_…`).
- ADR-0011: Paddle Billing as a provider with an own REST client (amends ADR-0003). The
  non-goal "other payment providers" in `docs/architecture.md` now reads "other than Stripe and
  Paddle".
- New package `StoreBilling.Paddle` (AOT-compatible; no dependency outside
  `Microsoft.Extensions.*`), first part. It has no DI registration, API client or verifier yet:
  - `PaddleOptions` (environment, API key, webhook secrets, tolerance, API version, account token
    `custom_data` key, API base URL). The environment is explicit (Production or Sandbox): a
    Paddle webhook has no live flag. The API key must be a `pdl_live_apikey_…` or
    `pdl_sdbx_apikey_…` key that matches the environment; keys without the `pdl_` prefix are
    rejected.
  - `PaddleWebhookVerifier`: the `Paddle-Signature` header (`ts=…;h1=…`, HMAC-SHA256 over
    `{ts}:{raw body}`, any matching `h1` for each configured `pdl_ntfset_…` secret, constant-time
    compare), a timestamp window checked after the signature (default 5 seconds, at most
    1 hour), a 1 MiB body limit. Returns a `PaddleEvent` (event ID, type, `OccurredAt`,
    notification ID and the ID of `data`). Failures are `SignatureVerificationException` with
    `MalformedData`, `InvalidSignature` or `TimestampOutOfTolerance`.
  - Options validation (`PaddleOptionsValidator`, internal), run on start by `AddPaddle`.
- Release workflow: the package count check expects ten packages.
- `StoreBilling.Paddle`, second part (issue #77):
  - `PaddleEvent.Data` (`PaddleEventData`: ID, status, origin, adjustment action and type, scheduled
    change action, subscription and transaction IDs) replaces `PaddleEvent.DataId`. Both are
    unreleased, so this breaks nothing.
  - `IPaddleNotificationParser` and `PaddleNotificationParser.Parse` (no network call) return a
    `PaddleNotification` (entity type and ID, subscription ID, transaction ID). The kind table is
    in ADR-0011: `subscription.past_due` is `SubscriptionOnHold`; the first `transaction.completed`
    of a subscription is `Unknown`; a full approved refund and a chargeback are `Refunded`; a
    partial refund is `Unknown`; a chargeback warning is `RefundReviewRequested`; a reversal is
    `RefundReversed`.
  - `AddPaddle(configure)`: options validated on start, the webhook verifier (singleton) and the
    parser (transient). No `IStoreVerifier` and no HTTP client yet.
  - `PaddleNotification` exposes `Status`, `AdjustmentType` and `ScheduledChangeAction`.
    `subscription.updated` is always `SubscriptionUpdated` (a scheduled change is a level, not an
    edge). `subscription.trialing` is the start of a trial; `subscription.activated` after a trial is
    `SubscriptionUpdated` (Paddle sends it when the trial ends). A one-off `subscription_charge`
    transaction is `PurchaseCompleted`. A partial chargeback is `Unknown`, like a partial refund.
    A refund kind is idempotent by adjustment ID plus kind, not by event ID alone.
  - README section "Paddle quick start (webhooks)". ADR-0011 has the event table and the result
    of the check of the adjustment actions and statuses against the Paddle docs.

- `StoreBilling.Paddle`, third part (issue #77), the package is complete:
  - `PaddleApiClient`: GET only, `Bearer` key, `Paddle-Version`, the live or sandbox host by
    `PaddleOptions.Environment`, no retry (add a resilience handler; a 429 carries `RetryAfter`).
    Reads subscriptions, transactions, adjustments and the event stream; `StoreApiException` for
    every failure, without the Paddle error detail.
  - `PaddleVerifier : IStoreVerifier` (`VerifySubscriptionAsync` with `sub_…` or `txn_…`,
    `VerifyPurchaseAsync` with `txn_…`, `ListSubscriptionsAsync` for reconciliation) and
    `PaddleMapper`. `past_due` is `OnHold`; a canceled subscription is `Refunded` or `Revoked` after
    an approved full refund or chargeback of its last transaction. The README and ADR-0011 have
    the full mapping.
  - `IPaddleNotificationParser.GetEventAsync` and `ListEventsAsync`; `PaddleNotification.Subscription`
    and `.Purchase` hold the current state. The parser constructor takes the client and the verifier.
  - `AddPaddle(configure, configureHttpClient)` registers the typed `HttpClient`, `PaddleVerifier`
    (also as `IStoreVerifier` and keyed by `Store.Paddle`) and the parser.
  - README section "Paddle quick start (web payments)" and the Paddle part of the host guide
    ("Recovering missed notifications").
  - Paddle has no read-event-by-ID call: `GetEventAsync` reads the time from the event ID (a ULID) and
    pages the event stream until the exact ID; it returns `null` for an event that is not in the
    stream (ADR-0011).
  - The price reads the decimals of the 33 currencies in the Paddle docs (CLP, JPY, KRW and VND have
    none); another currency gives no price. A subscription with no end time is `Unknown`. The account
    token is the subscription's value on every entry point; a differing or transaction-only token gives
    `null`.

### Changed

- CI: a failed test is re-run once (`scripts/test-retry.sh`, xUnit on VSTest). A test that passes on
  the re-run is reported as flaky in the job summary and does not fail the job; a test that fails
  again fails the job. Only the failed tests are re-run. Test artifacts are kept for 7 days.

## [1.1.0] - 2026-12-13

### Upgrade notes

- The EF Core stores need one host migration (two new tables, five nullable columns): run
  `dotnet ef migrations add` after you update. The packages ship no migrations (ADR-0007). The
  migration only adds; it changes no data. See "Update from 1.0" in the README.
- On SQLite, a host transaction must be `BEGIN IMMEDIATE` (the default of
  `Database.BeginTransaction`).
- A host `IEntitlementStore` compiles without a change: `ApplyStoreGrantAsync` has a default body.
  Such a store records no history.

### Added

- Entitlements: an append-only subscription event history (ADR-0010). `IEntitlementService`
  records `SubscriptionEvent` rows (`Started`, `Renewed`, `Resubscribed`, `AutoRenewDisabled`,
  `AutoRenewEnabled`, `PlanChanged`, `GracePeriodEntered`, `OnHold`, `Recovered`, `Expired`,
  `Refunded`, `Revoked`) and one `SubscriptionChain` row for each subscription (start, first offer,
  free trial, auto-renew off time, end and end reason). The history comes from the difference
  between the stored grant and the newer snapshot, for the App Store, Google Play and Stripe. A
  redelivery records nothing. Purchases record nothing. History starts at the upgrade; there is no
  backfill.
- Entitlements: `IEntitlementStore.ApplyStoreGrantAsync` (with a default body that calls
  `UpsertStoreGrantAsync`, so a host store compiles without a change and records no history) and
  the optional `ISubscriptionEventQueries` (`FindSubscriptionChainAsync`,
  `ListSubscriptionEventsAsync`), registered by `UseInMemoryStore()` and every EF Core `Use…Store`.
- Entitlements: `StoreGrant.ChainId`, `AutoRenews`, `OfferType`, `IsFreeTrial` and `StartedAt`.
- Entitlements: the optional `ISubscriptionStatisticsQueries` for dashboards, implemented by the
  in-memory store and the EF Core stores and registered by `UseInMemoryStore()` and every EF Core
  `Use…Store`: `GetActiveSubscriptionsAsync` (active subscriptions now, distinct subjects, by
  store), `GetPeriodStatisticsAsync` (one half-open UTC interval: new subscriptions and trials,
  returns, auto-renew off and on, expirations, losses, active at the start, churned, trial to paid
  for mature trials) and `GetDailyStatisticsAsync` (the same counts for each local day of a range in
  a time zone). Production is the default; sandbox is opt-in. An interval or a range is at most 400
  days, and an end after `Now` is moved back to `Now`. No new tables or columns.
- `SubscriptionSnapshot.IsFreeTrial`: App Store `offerDiscountType = FREE_TRIAL`, Google Play offer
  phase `freeTrial`, Stripe status `trialing`. A paid introductory price is not a free trial.

### Changed

- Entitlements EF Core: two new tables (`subscription_chains`, `subscription_events`) and five
  nullable columns on `store_grants` (`chain_id`, `auto_renews`, `offer_type`, `is_free_trial`,
  `started_at`). The packages ship no migrations: run `dotnet ef migrations add` once. The
  migration only adds; it changes no data. A subscription write is now one transaction with a
  lock on its chain row (the host's transaction when there is one). On SQLite, a host
  transaction must be `BEGIN IMMEDIATE` (the default of `Database.BeginTransaction`).

## [1.0.0] - 2026-12-10

### Changed (breaking)

- Entitlements EF Core: the PostgreSQL store moved into the new package
  `StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql` (ADR-0009). The core package
  `StoreBilling.Entitlements.EntityFrameworkCore` is provider-neutral now. Removed from the core:
  `EntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlements`,
  `EntityFrameworkEntitlementsBuilderExtensions.UseEntityFrameworkCoreStore<TContext>` and the public
  constructors of `EntityFrameworkEntitlementStore` and `EntityFrameworkEntitlementCatalogStore`
  (both are abstract base classes now). The tables, the columns and the PostgreSQL SQL do not change.
  Update steps for a PostgreSQL host:
  1. Add `StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql` (the same version as the core).
  2. `ApplyStoreBillingEntitlements(…)` → `ApplyStoreBillingEntitlementsForPostgreSql(…)` (same arguments).
  3. `UseEntityFrameworkCoreStore<TContext>()` → `UsePostgreSqlStore<TContext>()`.
  4. `new EntityFrameworkEntitlementStore(context)` → `new PostgreSqlEntitlementStore(context)`;
     `new EntityFrameworkEntitlementCatalogStore(…)` → `new PostgreSqlEntitlementCatalogStore(…)`.
  5. `dotnet ef migrations add` gives an empty migration.
- Entitlements EF Core: a store key, a subject type or a subject ID that ends with a space is
  rejected with an `ArgumentException`, on every database (SQL Server ignores trailing spaces
  when it compares text, so `"alice "` would read the grants of `"alice"`).

### Added

- New package `StoreBilling.Entitlements.EntityFrameworkCore.SqlServer` (#66): the EF Core store on
  SQL Server 2019+ and Azure SQL Database. `ApplyStoreBillingEntitlementsForSqlServer`,
  `SqlServerEntitlementStore`, `SqlServerEntitlementCatalogStore`, `UseSqlServerStore<TContext>`.
  Text columns use the collation `Latin1_General_100_BIN2`; the keys are limited to 800 (store
  key), 64 (subject type) and 768 (subject ID) characters; times are `datetimeoffset(6)`.
  The statements that find store grants by `(store, store_key)` seek only that unique index, and
  a subject deletion takes its exclusive lock on the index entry at once, so parallel writes,
  reads and subject deletions of one subject do not deadlock, with `READ_COMMITTED_SNAPSHOT` on or off. Outside a host transaction, a write that SQL Server ends as a deadlock victim runs again.
- New package `StoreBilling.Entitlements.EntityFrameworkCore.Sqlite`: the EF Core store on SQLite.
  `ApplyStoreBillingEntitlementsForSqlite` (no schema), `SqliteEntitlementStore`,
  `SqliteEntitlementCatalogStore`, `UseSqliteStore<TContext>`. Times are `INTEGER` UTC
  microseconds since 1970-01-01. One writer for each database file.
- New package `StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql`:
  `ApplyStoreBillingEntitlementsForPostgreSql`, `PostgreSqlEntitlementStore`,
  `PostgreSqlEntitlementCatalogStore`, `UsePostgreSqlStore<TContext>`.
- The provider packages depend on the core with an exact version, and reference no EF Core
  provider: the host brings it. The README lists the differences between the three databases.

## [0.3.0] - 2026-12-06

### Added

- Entitlements: `IEntitlementService.RevokeGrantAsync(subject, grantId, revokedBy, reason, ct)`
  revokes a manual grant only when it belongs to the subject; a grant of another subject gives
  `false` and changes nothing. For an admin tool that shows the grants of one user.
- Entitlements: `IEntitlementStore.FindManualGrantAsync(subject, id, ct)` with a default body that
  pages `ListManualGrantsAsync` (100 for each page), so a host store compiles and works without a
  change. The in-memory and EF Core stores override it with one query.
- Entitlements: the optional interface `IEntitlementAdminQueries` with `ObservedProduct`:
  `ListObservedProductsAsync(limit)` (the distinct products of the line items of all store grants,
  newest first, 1 to 1000), `CountManualGrantSubjectsAsync(key, now)` (subjects with a manual grant
  that is not revoked and has not ended; a grant that starts later counts) and
  `CountStoreGrantSubjectsAsync(products, now)` (subjects with a store grant that gives access now
  through one of the products). `InMemoryEntitlementStore` and `EntityFrameworkEntitlementStore`
  implement it. `UseInMemoryStore()` and `UseEntityFrameworkCoreStore<TContext>()` register it
  (scoped) as the registered `IEntitlementStore`; for a host store without it,
  `GetService<IEntitlementAdminQueries>()` returns `null`.
- Entitlements: the constant `ManualGrantRequest.MaxReasonLength` (500), for a form model.
- Docs: event 6011 (the stored catalog differs from the in-code seed) and how a host that edits the
  catalog at run time filters it; ADR-0004 "Extending interfaces".

### Changed

- Entitlements: `IEntitlementService` has a new member (the `RevokeGrantAsync` overload above). The
  package implements the interface, so only a hand-written implementation, for example a test
  fake, must add the member. No change for a host `IEntitlementStore`.
- Package validation compares with 0.2.1.

## [0.2.1] - 2026-12-05

### Fixed

- Entitlements: a Google Play replacement no longer supersedes a linked grant of another subject.
  In 0.2.0, `ApplyAsync` for subject A with a `LinkedPurchaseToken` of a grant of subject B marked
  B's grant as superseded, so B lost access through a write for A. The service now supersedes only
  when the linked grant has the same subject as the new grant (the same rule as the upsert); a
  cross-subject link is skipped with the new log event 6008 (Warning, no token or subject in the
  message), and the old grant ends through its own snapshots. `ApplyResult.SupersededLinked` is
  `false` in that case. Applies to `ApplyAsync` and `RefreshAsync` and to every store; no public
  API change.

## [0.2.0] - 2026-12-04

Adds the Stripe provider and the optional entitlements packages, and fixes the mapping of a
timeout from a host handler. The package set grows from three to six packages. Before 1.0 a minor
version can contain breaking changes; the list is under "Changed" (read it before you update).

### Added

- `Store.Stripe`, `NotificationKind.SubscriptionUpdated` (the subscription changed and no more
  exact kind applies) and `VerificationFailure.TimestampOutOfTolerance` (the signed timestamp is
  outside the accepted window). All three are appended at the end of their enums, so the existing
  numeric values do not change. A `switch` on these enums without a `default` branch gets a
  compiler warning (CS8509/CS8524) after the update; add a `default` branch.
- `PurchaseProof.Token` docs: the Stripe token forms (`sub_…`, `pi_…`, `cs_…`).
- ADR-0008: Stripe through an own REST client (amends ADR-0003).
- New package `StoreBilling.Stripe` (AOT-compatible; no dependency outside
  `Microsoft.Extensions.*`), first part:
  - `StripeOptions` (key, webhook secrets, tolerance, API version, account token metadata key,
    API base URL) and `StripeApiVersion.Default` (`2026-11-18.endive`).
  - `StripeWebhookVerifier`: the `Stripe-Signature` header (HMAC-SHA256 over `{t}.{raw body}`,
    any matching `v1` for each configured secret, constant-time compare, `v0` ignored), a
    5-minute timestamp window checked after the signature, a 1 MiB body limit, the event mode
    against the key mode, Connect events rejected, and the ID shape `^[a-z]+_[A-Za-z0-9_]+$`
    (at most 255 characters) for the event ID. Returns a `StripeEvent` with the IDs and stable keys
    only. The object shape never rejects a signed event: an object ID that is missing (for
    example `invoice.upcoming`) or badly shaped reads as `null`.
  - `IStripeNotificationParser.Parse` / `StripeNotificationParser`: a synchronous webhook parse
    with no Stripe API call. `StripeNotification` gives the event ID, the kind, the object type and
    ID, and the subscription or PaymentIntent ID. The kind of `customer.subscription.updated`
    comes from `previous_attributes`: a plan change only when an item price or quantity changed
    (not on each renewal). `checkout.session.completed` with `payment_status=unpaid` gives
    `Unknown`; an event without an object ID gives `Unknown`.
- `StoreBilling.Stripe`, second part:
  - `StripeApiClient`: a read-only REST client (GET only, no `Idempotency-Key`) with
    `Stripe-Version` pinned per request, a `Bearer` key (a restricted read-only key is
    recommended) and source-generated JSON. Subscriptions (`expand[]=latest_invoice`), Checkout
    Sessions (`expand[]=line_items`), the session of a subscription or a PaymentIntent, PaymentIntents
    (`expand[]=latest_charge`), disputes of a PaymentIntent, subscription pages, and the pages of a
    session's line items and of a subscription's items. IDs are
    checked (`^[a-z]+_[A-Za-z0-9_]+$`, at most 255 characters) before a request. 408, 429, 5xx,
    timeouts (also a host or Polly timeout) and network errors are transient; the
    `Stripe-Should-Retry` header overrides the status rule; `ErrorCode` is the Stripe `error.code`
    (else `error.type`). 401 and 403 say to check the key and its permissions. The client does not
    retry.
  - Raw models `StripeSubscription`, `StripeSubscriptionItem`, `StripePrice`, `StripeInvoice`,
    `StripeCheckoutSession`, `StripeLineItem`, `StripePaymentIntent`, `StripeCharge`,
    `StripeDispute`, `StripeList<T>`. A reference field reads as the ID whether Stripe expanded it
    or not. `ToString()` leaves out metadata, the customer and `client_reference_id`.
  - `StripeMapper`: `incomplete` → `Pending`; `trialing`, `active` → `Active` (a trial is
    `Introductory` and lasts to `trial_end`); `past_due` → `GracePeriod` until the latest invoice's
    `next_payment_attempt`, else `OnHold` (always for `send_invoice`); `unpaid` → `OnHold`;
    `paused` → `Paused`; `canceled`, `incomplete_expired` → `Expired`. Each subscription item is a
    `LineItem` with the product as `ProductId`, the price as `PlanId` and its own period end.
    `cancel_at_period_end` or `cancel_at` → `AutoRenews = false`. A one-time payment is keyed by its
    PaymentIntent (`pi_…`, `PurchaseToken = null`); a full refund or a lost dispute gives
    `Refunded`, a partial refund or an open dispute stays `Purchased`. Prices use Stripe's
    zero-decimal currencies (ISK and UGX stay two-decimal, as the API sends them).
  - `StripeVerifier` (`IStoreVerifier`): `VerifySubscriptionAsync` takes `sub_…` or a
    `mode=subscription` `cs_…`; `VerifyPurchaseAsync` takes `pi_…` or a `mode=payment` `cs_…`. A
    token of another shape fails with `MalformedData` before any request. The object mode must
    match the key mode (`EnvironmentNotAccepted`). A non-empty `PurchaseProof.ProductId` must be the
    product or the price of an item (`ProductMismatch`). The account token is the metadata value
    (`AccountTokenMetadataKey`), else the session `client_reference_id`; a different
    `client_reference_id` is logged (event 3001), the metadata wins. `ObservedAt` is read before
    the request that returns the state. `AcknowledgeAsync` does nothing.
    `ListSubscriptionsAsync(StripeSubscriptionQuery)` pages 100 at a time for reconciliation.
    When a session's `line_items` or a subscription's `items` has more (`has_more`), the verifier
    reads the other pages before the product check and the mapping.
  - `AddStripe`: options validated on start, `StripeWebhookVerifier` singleton, typed
    `StripeApiClient` (30-second timeout, headers redacted, default HTTP loggers removed),
    `IStripeNotificationParser`, and `StripeVerifier` as itself, as `IStoreVerifier` and keyed
    `Store.Stripe`. Log events 2001, 2002, 3001 and 3002; none holds a key, a URI, a body,
    metadata or a customer value.
- `StoreBilling.Stripe`, third part. `StoreBilling.Entitlements`,
  `StoreBilling.Entitlements.EntityFrameworkCore` and `StoreBilling.Stripe` are new packages in
  this release, so a release publishes six packages:
  - `IStripeNotificationParser.GetEventAsync(eventId)` (the worker step): reads the event by ID
    (`GET /v1/events/{id}`, authenticated with the key, no signature), then the fresh state through
    `StripeVerifier` into the new `StripeNotification.Subscription` / `Purchase` fields (always
    `null` after `Parse`). Subscription and invoice events read the subscription (the invoice
    subscription from `parent.subscription_details`); Checkout and PaymentIntent events read the
    subscription or the payment; unmapped types and objects without an ID read nothing.
  - Refunds and disputes (`charge.refunded`, `refund.failed`, `charge.dispute.created`,
    `charge.dispute.closed`): the owner of the PaymentIntent is its Checkout Session, else its
    invoice payment (`GET /v1/invoice_payments?payment[type]=payment_intent&payment[payment_intent]=…`,
    `expand[]=data.invoice`; since API version `2025-03-31.basil` a charge and a PaymentIntent have no
    `invoice` field), else the payment alone. A one-time payment is `Refunded` after a full refund or
    a lost dispute. A refund or a lost dispute of a subscription payment keeps a live subscription
    live; only an ended subscription (`canceled`, `incomplete_expired`) becomes `Refunded`
    (`RevocationReason.Other`, full refund) or `Revoked` (`RevocationReason.Unknown`, lost dispute).
    A `payment_intent.*` event of a subscription invoice (a renewal) gives the subscription, not a
    purchase. A non-transient error of the invoice lookup (for example a key without invoice read
    access) gives log event 4002 and no subscription snapshot; the payment state is still read, so a
    refund of a one-time payment still ends access. A transient error is thrown for a worker retry.
  - `IStripeNotificationParser.ListEventsAsync(since, types)`: recovery after missed webhooks, 100
    events per request with `starting_after` paging, up to 20 exact types (a `*` wildcard is rejected:
    Stripe allows it only in the single `type` filter), IDs and
    kinds only.
  - `StripeApiClient.GetEventAsync`, `ListEventsAsync` and `FindInvoicePaymentAsync`; raw models
    `StripeInvoicePayment`, `StripeInvoiceParent`, `StripeInvoiceSubscriptionDetails` and
    `StripeInvoice.Parent`.
  - Host integration guide: "Web purchases with Stripe" (Checkout, webhook endpoint, worker,
    recovery, access rules, restricted key permissions, store rules on links to web payments).
    README and architecture: Stripe.

- `LineItem.PlanId`: the Google Play base plan of a subscription item, or the purchase option of
  a one-time item (the same value as `PurchaseOptionId`). `null` for the App Store.
- `LineItem.ExpiresAt`: the end of the paid period of one item (Google Play `expiryTime` of a
  subscription line item).
- `SubscriptionSnapshot.LineItems`: the items of the subscription. App Store: one item with the
  product and `offerIdentifier`. Google Play: one item for each `lineItems[]` entry. Empty for a
  snapshot that the host builds without it.
- `SubscriptionSnapshot.ObservedAt` and `PurchaseSnapshot.ObservedAt`: when the store state was
  observed. The verifiers and the Google Play notification parser set the clock time just before
  the API call that returns the state; the App Store notification parser sets the `signedDate` of the notification. `null`
  for a snapshot that the host builds itself.
- ADR-0006: entitlements as an optional stateful layer (amends ADR-0001 and ADR-0003).
- New package `StoreBilling.Entitlements` (optional; depends on the core, not on a store
  package; AOT-compatible):
  - Catalog: `EntitlementCatalog` (immutable, validated, versioned) with `FeatureDefinition`,
    `EntitlementDefinition`, `ProductMapping` and `ProductRef` (store product with an optional plan
    and offer; union matching), `IEntitlementCatalogProvider` and `IEntitlementCatalogStore`
    (whole-catalog save with an optimistic version check).
  - Grants and storage: `EntitlementSubject`, `StoreGrant` (`GrantsAccess(now)`; `ToString()`
    hides Google Play tokens and the account token), `ManualGrant`, `ActiveGrants` and
    `IEntitlementStore` (atomic compare-and-set on the newest `ObservedAt`, filtered read query,
    paged history, refresh list, supersede, manual grants, subject deletion).
    `InMemoryEntitlementStore` and `InMemoryEntitlementCatalogStore` for tests and one-instance hosts.
  - `IEntitlementService`: `GetAccessAsync`, `HasFeatureAsync` and `HasEntitlementAsync` computed at
    read time (`AccessSet`, `ActiveEntitlement`, `UnknownEntitlementKeys`), `GrantAsync` and
    `RevokeGrantAsync` for manual grants (`ManualGrantRequest`).
  - `EntitlementCatalogCache` (singleton; `EntitlementOptions.CatalogCacheDuration`, default
    30 s; `Invalidate()` after a save).
  - `AddEntitlements(...)` on the `AddStoreBilling()` builder, with an in-code catalog
    (`AddFeature`, `AddEntitlement`, `MapProduct`, `AddCatalog`) and `UseInMemoryStore()`.
  - Snapshot rules: `IEntitlementService.ApplyAsync` (purchase endpoint: the host gives the subject
    and its account token) and `RefreshAsync` (worker and reconciliation: the subject comes from the
    stored grant or from the grant of `LinkedPurchaseToken`) for `SubscriptionSnapshot` and
    `PurchaseSnapshot`, with `ApplyResult` and `ApplyOutcome` (`Applied`, `Stale`, `NotBound`,
    `AccountTokenMissing`, `AccountTokenMismatch`, `BoundToOtherSubject`, `EnvironmentNotAccepted`,
    `MissingStoreKey`). One account token rule for all stores (two UUIDs compare as UUIDs, two other
    values ordinal, one of each never matches). A snapshot that removes access from a stored grant
    always lands under the stored owner (`ApplyResult.BindingIssue`); a
    caller that is not the owner never gets the owner's grant. The newest `ObservedAt` wins.
    A Google Play replacement supersedes the linked purchase only when it gives access, and later
    applies retry it (`ApplyResult.SupersededLinked`). Log events 6001–6004.
  - `EntitlementOptions.AcceptedEnvironments` (default Production and Sandbox) and
    `EntitlementOptions.RequireAccountToken` (default `true`).
  - `InCodeEntitlementCatalog`: the in-code catalog as a public singleton, for stores that seed
    a database with it.
- New package `StoreBilling.Entitlements.EntityFrameworkCore` (optional; PostgreSQL only;
  `Microsoft.EntityFrameworkCore.Relational` 8.0.10 or later for `net8.0`, 10.0.0 or later for `net10.0`; not
  AOT-compatible). ADR-0007.
  - `modelBuilder.ApplyStoreBillingEntitlements(schema, tablePrefix)` adds the tables
    `store_grants`, `manual_grants` and `catalog` to the host's `DbContext`. No shipped
    migrations; internal entity types, no public `DbSet`.
  - `EntityFrameworkEntitlementStore`: every write is one statement (atomic
    `INSERT … ON CONFLICT … DO UPDATE … WHERE` compare-and-set on the newest `ObservedAt`), never
    calls `SaveChanges`, joins `Database.CurrentTransaction`; untracked reads; UTC times; the
    read path is one filtered query for each grant kind.
  - `EntityFrameworkEntitlementCatalogStore`: one row with a version; the in-code catalog seeds
    an empty database only; a different stored catalog logs Warning 6011; a save needs the stored
    version and clears the catalog cache only outside a host transaction (inside one, the host
    calls `EntitlementCatalogCache.Invalidate()` after its commit).
  - `UseEntityFrameworkCoreStore<TContext>(seedCatalogIfEmpty)` on the entitlements builder.
  - Startup check: another database provider, or a model without the tables, throws
    `StoreConfigurationException`.
- Host integration guide: "Access rules" has a part "With StoreBilling.Entitlements" (purchase
  endpoint, worker, reconciliation, acknowledge after a success). README: an entitlements section.

### Changed

Breaking changes (a minor version before 1.0 can break; each item says what to do):

- Record equality of `SubscriptionSnapshot` and `PurchaseSnapshot` now includes `ObservedAt`, and
  `SubscriptionSnapshot` equality includes `LineItems` (by reference, like `ProductIds`). Two
  reads of the same store state are not equal any more. Compare the fields that you need, or
  compare with `ObservedAt` set to `null`. The same applies to `GetHashCode()`, so a snapshot as a
  dictionary or hash set key behaves differently.
- New enum values: `Store.Stripe`, `NotificationKind.SubscriptionUpdated` and
  `VerificationFailure.TimestampOutOfTolerance`. They are appended, so the numeric values of the
  existing members do not change. A `switch` expression on these enums without a `default` branch
  compiles with a warning (CS8509), and an error when warnings are errors; code that lists all
  `Store` values (for example `Enum.GetValues<Store>()`) now sees Stripe. Add a `default` branch.
  `Store`, `NotificationKind` and `VerificationFailure` say in their remarks that a minor version
  can add values.
- Snapshots now carry data that 0.1.0 left empty or did not have: `SubscriptionSnapshot.LineItems`
  (App Store: one item; Google Play: one item for each line item), `LineItem.PlanId` and
  `LineItem.ExpiresAt` (Google Play), and `ObservedAt` on the snapshots that the verifiers and
  notification parsers return. Code that built a comparison on the 0.1.0 shape (for example a
  snapshot equality test in your tests) must account for it.
- A timeout from a handler that the host added to the HTTP clients (`TimeoutException` or a Polly
  `TimeoutRejectedException`) is now thrown as `StoreApiException` with `IsTransient = true`,
  not as the raw exception (see "Fixed"). A `catch` for `TimeoutException` or
  `TimeoutRejectedException` around a verifier call must catch `StoreApiException` instead.

Other changes:

- Public API additions of the existing packages are all in the lists above and under "Added":
  `LineItem.PlanId`, `LineItem.ExpiresAt`, `SubscriptionSnapshot.LineItems`,
  `SubscriptionSnapshot.ObservedAt` and `PurchaseSnapshot.ObservedAt`. No member of 0.1.0 is
  removed or renamed; package validation compares `StoreBilling`, `StoreBilling.AppStore` and
  `StoreBilling.GooglePlay` with 0.1.0 on pack.

### Fixed

- A timeout from a handler that the host adds to the HTTP clients (`TimeoutException` or Polly
  `TimeoutRejectedException`) now becomes `StoreApiException` with `IsTransient = true`, in the
  App Store and Google Play API clients and the Google token request. Caller cancellation still
  throws `OperationCanceledException`.

## [0.1.0] - 2026-12-04

First release.

### Added

- Host integration guide: `docs/guides/host-integration.md`.
- Targets `net8.0` and `net10.0`.
- Solution, CI (lint, tests, content check) and release workflow.
- Release workflow checks: the tag is on `main`, `CHANGELOG.md` has a section for the version,
  content check, vulnerable packages, tests on Linux, Windows and macOS. Publishing uses nuget.org
  trusted publishing (OIDC) and makes a GitHub release with the packages. Package validation runs
  on pack.
- Security checks: security analyzers as build errors, NuGetAudit, gitleaks and vulnerable-package scan in CI.
- `SubscriptionSnapshot`, `SubscriptionStatus`, `Store` and `StoreEnvironment` in `StoreBilling`.
- Core types: `StoreEnvironments`, `PurchaseProof`, `ISubscriptionVerifier`, `IStoreVerifier`,
  `CompositeSubscriptionVerifier`, `PurchaseSnapshot`, `LineItem`, `PurchaseState`, `Ownership`,
  `OfferType`, `RevocationReason`, `StoreNotification` and `NotificationKind`.
- Exceptions: `StoreBillingException`, `SignatureVerificationException`, `VerificationFailure`,
  `StoreApiException` and `StoreConfigurationException`.
- New optional fields on `SubscriptionSnapshot` (latest transaction, start date, renewal product,
  offer type, price, currency, ownership, revocation reason).
- Public API tracking with `Microsoft.CodeAnalysis.PublicApiAnalyzers` (`PublicAPI.*.txt` files).
- `StoreBilling` references `Microsoft.Extensions.DependencyInjection.Abstractions`.
- `StoreBilling.AppStore`: `AppStoreOptions`, raw models (`JwsTransaction`, `JwsRenewalInfo`,
  `NotificationPayload`, `NotificationData`) with source-generated `System.Text.Json` metadata.
- `SignedDataVerifier`: verifies signed transactions, renewal info and notification payloads (ES256
  only, `x5c` chain to the embedded Apple Root CA - G3 through the pinned `x5c[1]`, Apple
  certificate extensions, P-256 signature in IEEE P1363 format, bundle ID, app Apple ID for
  Production notifications, accepted environments). StoreKit testing data (`Xcode`,
  `LocalTesting`) is rejected. Optional online revocation check that fails closed.
- `StoreBilling.AppStore` references `Microsoft.Extensions.Options` and
  `Microsoft.Extensions.Logging.Abstractions`.
- `AddStoreBilling()` and `StoreBillingBuilder` in `StoreBilling`: register `TimeProvider.System`
  and `ISubscriptionVerifier` as the composite.
- `AppStoreServerApiClient`: Get Transaction Info, Get Transaction History, Get All Subscription
  Statuses and Request a Test Notification. A new ES256 token for each request; Production and
  Sandbox base URLs from the options; Apple errors map to `StoreApiException` (429, 5xx, network
  errors, timeouts and the retryable 404 codes `4040002` and `4040004` are transient). No retries
  in the library. The client logs no header value, base URLs must use https, a response with a
  null signed field is a `StoreApiException`, and a client you create yourself is `IDisposable`
  (it owns its key). Response models: `TransactionInfoResponse`, `HistoryResponse`, `StatusResponse`,
  `SubscriptionGroupIdentifierItem`, `LastTransactionsItem`, `SendTestNotificationResponse`,
  `TransactionHistoryRequest`.
- `AppStoreMapper`: maps verified transactions and renewal info to `SubscriptionSnapshot` and
  `PurchaseSnapshot` (status 5 uses `revocationType` first), and notification types to
  `NotificationKind`.
- `AppStoreVerifier` (`IStoreVerifier`): a signed transaction calls the API in its own environment;
  a transaction ID calls Production, then Sandbox only on error `4040010`. Subscriptions come from
  Get All Subscription Statuses. One-time purchases accept only non-consumable products with the
  product ID of the proof. `AcknowledgeAsync` does nothing.
- `IAppStoreNotificationParser` and `AppStoreNotificationParser`: verify a notification and the
  signed transaction and renewal info inside it; return `AppStoreNotification` with the kind and
  a snapshot.
- `AddAppStore()`: options validated on start (bundle ID; app Apple ID when Production is
  accepted; API credentials all or none; P-256 key), typed HTTP client with a 30-second timeout and
  a hook for the host, keyed `IStoreVerifier` registration.
- `StoreBilling.AppStore` references `Microsoft.Extensions.Http`.
- `NotificationKind`: `SubscriptionOnHold`, `SubscriptionPaused`, `SubscriptionPauseScheduleChanged`,
  `SubscriptionPendingPurchaseCanceled`, `PurchaseCanceled` and `RefundReviewRequested` (added at the
  end; the existing values do not change).
- `StoreBilling.GooglePlay`: `GooglePlayOptions` and raw models with source-generated
  `System.Text.Json` metadata: `SubscriptionPurchaseV2` (with its line items, plans, offers, money
  and state contexts), `ProductPurchaseV2` (with `ProductLineItem`, `ProductOfferDetails`,
  `PurchaseStateContext`) and `DeveloperNotification` (with the subscription, one-time product,
  voided purchase, pending refund review and test blocks). Store enums stay strings or numbers;
  int64 values are read from strings or numbers. `ToString()` hides purchase tokens, refund tokens
  and account identifiers.
- `PushTokenVerifier`: verifies the Pub/Sub push OIDC token (RS256 only, Google signing keys,
  issuer, audience, time with 60 seconds of tolerance, `email` and `email_verified`). Keys that
  cannot be read give a transient `StoreApiException`. Key requests use the named client
  `StoreBilling.GooglePlay.Auth` with a 30-second timeout and no retry.
  The `iat`, `exp` and `nbf` claims must be in the range 0 to 9999-12-31, and `alg` is read with the
  same parser as the library (a duplicate or case-variant `alg` key is rejected).
- `StoreBilling.GooglePlay` references `Google.Apis.Auth` 1.78.0, `Microsoft.Extensions.Http`,
  `Microsoft.Extensions.Options` and `Microsoft.Extensions.Logging.Abstractions`. The package is
  not AOT-compatible (`Google.Apis.Auth` brings `Newtonsoft.Json`).
- `PlayDeveloperApiClient`: `GetSubscriptionAsync` (`purchases.subscriptionsv2.get`),
  `GetProductPurchaseAsync` (`purchases.productsv2.getproductpurchasev2`),
  `AcknowledgeSubscriptionAsync`, `AcknowledgeProductPurchaseAsync` and `ListVoidedPurchasesAsync`
  (`purchases.voidedpurchases.list`, with `VoidedPurchasesRequest`, `VoidedPurchasesListResponse`,
  `VoidedPurchase`, `TokenPagination` and `PageInfo`). OAuth access tokens for the service account
  in `ServiceAccountJson` (scope `androidpublisher`), cached by `Google.Apis.Auth`. Google errors map
  to `StoreApiException` (408, 429, 5xx, network errors and timeouts are transient; `ErrorCode` is
  the first error reason, else the status). No retries in the library; the client logs no header
  value.
- `GooglePlayMapper`: maps `SubscriptionPurchaseV2` to `SubscriptionSnapshot` and `ProductPurchaseV2`
  to `PurchaseSnapshot` (a purchase with no refundable quantity left is `Refunded`), and every
  documented RTDN code to `NotificationKind`.
- `GooglePlayVerifier` (`IStoreVerifier`): verifies subscription and one-time purchase tokens (the
  one-time product must match the proof; a test purchase is `Sandbox`). `AcknowledgeAsync` reads the
  purchase first (idempotent) and finds the kind with a subscription read; the typed
  `AcknowledgeSubscriptionAsync` and `AcknowledgePurchaseAsync` skip that read. A pending purchase
  throws `InvalidOperationException`.
- `IGooglePlayNotificationParser` and `GooglePlayNotificationParser`: `ParsePushAsync` verifies the
  Pub/Sub push token before it reads the body; `ParseMessageAsync` parses pull messages. Checks the
  package name and the single notification block, and returns `GooglePlayNotification` with the
  current state from the API (`ResolveState`). When that state is `EXPIRED`, RTDN 12 sets `Revoked`
  and a voided full refund of a subscription sets `Refunded`, with a `RevocationReason`; a refund of
  one order of a live subscription keeps the live status. The HTTP clients have no default
  `IHttpClientFactory` loggers, because they write the request URI and the purchase token is part of
  it.
- `AddGooglePlay()`: options validated on start (package name; service account key that
  `Google.Apis.Auth` can read, required while `ResolveState` is true; push audience and email
  together; https URLs), one shared access token cache, typed HTTP client with a 30-second timeout
  and a hook for the host, the named client `StoreBilling.GooglePlay.Auth` for Google keys and
  tokens, `GooglePlayVerifier` as itself, as `IStoreVerifier` and as a keyed service.
- README: Google Play quick start, a sample for both stores, and recovery of missed Google Play
  refunds with the voided purchases list.

### Changed

- `ToString()` of `PurchaseProof`, `PurchaseSnapshot` and `SubscriptionSnapshot` hides tokens, including
  a Google Play purchase token in `SubscriptionSnapshot.SubscriptionId`.
- ADR-0003 allows `Microsoft.Extensions.DependencyInjection.Abstractions` in the core; ADR-0001
  says the App Store adapter keeps no API token cache.
- Requests through the named client `StoreBilling.GooglePlay.Auth` apply the time limit in the
  handler, body included, and fail with `HttpRequestException` (inner `TimeoutException`), so the
  OAuth token refresh of `Google.Apis.Auth` does not try a timed-out request three times.

[Unreleased]: https://github.com/YuraBerez/store-billing-dotnet/compare/v1.1.0...HEAD
[1.1.0]: https://github.com/YuraBerez/store-billing-dotnet/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/YuraBerez/store-billing-dotnet/compare/v0.3.0...v1.0.0
[0.3.0]: https://github.com/YuraBerez/store-billing-dotnet/compare/v0.2.1...v0.3.0
[0.2.1]: https://github.com/YuraBerez/store-billing-dotnet/compare/v0.2.0...v0.2.1
[0.2.0]: https://github.com/YuraBerez/store-billing-dotnet/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/YuraBerez/store-billing-dotnet/releases/tag/v0.1.0
