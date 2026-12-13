# Plan: subscription event history

Status: PROPOSED (plan review pending). ADR: 0010 (written with the code). Issue: tracked outside this repo.
Consumer: a later statistics API and admin tools that count new, renewed and ended subscriptions.

## Implementation plan

**Approach.** Hosts feed snapshots, not notifications, into `IEntitlementService` (the guide: a notification is a trigger). So events come from the difference between the stored grant and the new snapshot, inside `ApplyCoreAsync`. Both stores and `RawType` stay out of the rule. One rule serves App Store, Google Play and Stripe. History starts at the release; no backfill.

**Contracts** (`StoreBilling.Entitlements`).
- `SubscriptionEvent` (append-only record): `Store`, `Environment`, `ChainId` (= `StoreGrant.StoreKey`: original transaction ID, purchase token, Stripe subscription ID), `Type`, `OccurredAt`, `OfferType`, `AutoRenews`, `ExpiresAt`, `ProductId`, `EndReason?`.
- `SubscriptionEventType`: `Started`, `Renewed`, `AutoRenewDisabled`, `AutoRenewEnabled`, `PlanChanged`, `GracePeriodEntered`, `Recovered`, `OnHold`, `Expired`, `Refunded`, `Revoked`. Trial to paid = first `Renewed` whose `OfferType` is `None` after a `Started` with `Introductory`.
- `SubscriptionChain` (summary, one row for each chain): `StartedAt`, `FirstOfferType`, `AutoRenewOffAt`, `EndedAt`, `EndReason` (`Cancelled` = expired with auto-renew off, `BillingFailure` = expired with auto-renew on, `Refunded`, `Revoked`, `Other`), `LastEventAt`.
- `StoreGrant` gets `AutoRenews`, `OfferType`, `StartedAt` (from `SubscriptionSnapshot`, which has them); they are the "before" state of the next diff.
- `IEntitlementStore.UpsertStoreGrantAsync(StoreGrant, IReadOnlyList<SubscriptionEvent> events, ct)`: default interface method, calls the old overload and drops the events. In-memory and EF stores override it. New read interface `ISubscriptionEventQueries` (events of a chain, chain summary); the statistics API builds on it.

**Mapping (snapshot diff, same for all stores).** No stored grant: `Started` (`OccurredAt = StartedAt ?? ObservedAt`; `FirstOfferType = OfferType`). Stored grant without a chain row (before the upgrade): create the row, no `Started`. `ExpiresAt` moved forward while active: `Renewed`. `AutoRenews` flips: `AutoRenewDisabled` or `AutoRenewEnabled` (sets `AutoRenewOffAt` once). `ProductIds` change: `PlanChanged`. Status to `GracePeriod`, `OnHold`, back to `Active`: matching event. Status to `Expired`, `Refunded`, `Revoked`: end event, `EndedAt`, `EndReason`. App Store, Google Play (`SubscriptionState`, `OfferType` from the offer phase) and Stripe (`trial_end` gives `Introductory`) are already mapped to the snapshot by the store packages; no store package changes.

**Idempotency.** (1) Same state as the stored grant gives an empty diff, so a redelivery writes nothing. (2) Backstop: unique `(store, chain_id, type, source_time)`, written with insert-or-ignore (`ExpiresAt` for period events, `ObservedAt` for the rest). A stale snapshot (lost compare-and-set) records nothing.

**Unit of work.** The service computes the events from `stored` and the snapshot, then calls the new upsert. The EF stores write grant, chain row and events in the host transaction; without one they open their own, so a grant never commits without its events.

**Files / data.** Core: new records and interface, `EntitlementService.Apply.cs`, `InMemoryEntitlementStore`. EF core package: entities `subscription_events`, `subscription_chains`, three new `store_grants` columns, dialect SQL. Provider packages (PostgreSql, SqlServer, Sqlite): dialect statements for insert-or-ignore and the chain update. `PublicAPI.Unshipped.txt`, CHANGELOG, README, host guide, ADR-0010 (amends ADR-0006 and 0007).

**Upgrade for hosts.** The package ships no migrations (ADR-0007). A host adds one migration after the upgrade: two new tables and three nullable columns, no data change. A host with its own `IEntitlementStore` changes nothing and gets no history.

**Tests.** Store contract suites (all stores, 3 providers): diff table above, redelivery, stale snapshot, rollback of the host transaction removes grant and events, first apply after upgrade. Service tests for each store's snapshot shape. Each provider test creates the schema from the model.

**Open questions.** (1) Google Play: a resubscribe makes a new purchase token linked to the old one; is that a new chain (recommended, counts as new) or the old chain? (2) "Migrations for 3 providers": package ships none, so add only a README migration note and SQL check in the provider tests, or ship scripts? (3) Event rows hold no subject ID; the statistics API counts per chain. Is a per-user count needed?
