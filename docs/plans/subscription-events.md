# Plan: subscription event history

Status: PROPOSED (plan review round 2). ADR: 0010 (written with the code). Issue: tracked outside this repo.
Consumer: a later statistics API and admin tools that count new, renewed, reactivated and ended subscriptions.

## Implementation plan

**Approach.** Hosts feed snapshots, not notifications, into `IEntitlementService` (the guide: a notification is a trigger). Events come from the difference between the stored grant, its chain and the new snapshot. One pure function `SubscriptionEventDiff.Compute(stored, chain, incoming)` in core holds the rule for all stores; the store calls it under a lock (see **Atomic write**). `RawType` stays out of the rule. History starts at the release; no backfill. Only `GrantKind.Subscription` records events; a purchase (`GrantKind.Purchase`) records none.

**Chain identity.** A chain is one subscription of one subject, from its first start to its final end, across lapses and replacements. `store_grants` gets `ChainId`, set on the first write and never changed.
- App Store: the original transaction ID (= `StoreKey`). A resubscribe, an upgrade, a downgrade and a crossgrade in the same subscription group keep it.
- Google Play: the `ChainId` of the grant at `LinkedPurchaseToken` when that grant is stored, else the own purchase token. So a replacement token (upgrade, downgrade, resubscribe) continues the root chain. A link to a grant that is not stored starts a new chain (logged).
- Stripe: the subscription ID. A plan change keeps it. Stripe gives no link between two subscriptions, so a new subscription after a cancellation is a new chain (open question 1).
- The chain row keeps `HeadStoreKey`: the newest grant of the chain. A new grant of the chain becomes the head. Snapshots of a grant that is not the head update the grant but record no events. So a superseded Google token that expires gives no end event (its end is the replacement, not churn); `MarkSupersededAsync` records nothing.

**Contracts** (`StoreBilling.Entitlements`).
- `SubscriptionEvent` (append-only record): `Store`, `Environment`, `ChainId`, `Type`, `OccurredAt`, `ObservedAt`, `OfferType`, `IsFreeTrial`, `AutoRenews`, `ExpiresAt`, `ProductId`, `EndReason?`.
- `SubscriptionEventType`: `Started`, `Renewed`, `Resubscribed`, `AutoRenewDisabled`, `AutoRenewEnabled`, `PlanChanged`, `GracePeriodEntered`, `OnHold`, `Recovered`, `Expired`, `Refunded`, `Revoked`.
- `SubscriptionChain` (one row for each chain): `ChainId`, `Store`, `Environment`, `HeadStoreKey`, `StartedAt`, `FirstOfferType`, `FirstIsFreeTrial`, `AutoRenewOffAt`, `EndedAt`, `EndReason` (`Cancelled` = expired with auto-renew off, `BillingFailure` = expired with auto-renew on, `Refunded`, `Revoked`, `Other`), `LastEventAt`, `IsLegacy`.
- `SubscriptionSnapshot.IsFreeTrial` (new, default `false`): App Store `offerDiscountType = FREE_TRIAL`, Google Play offer phase `freeTrial`, Stripe status `trialing`. A paid introductory price is `Introductory` but not a free trial, so trial to paid counts only free trials.
- `StoreGrant` gets `ChainId`, `AutoRenews?`, `OfferType?`, `IsFreeTrial?`, `StartedAt?`; the new records and `StoreGrant` mask the store key and `ChainId` in `PrintMembers`, the same as `StoreGrant.cs:86-104` (a Google chain ID is a purchase token).
- `IEntitlementStore.ApplyStoreGrantAsync(StoreGrant incoming, string chainId, SubscriptionEventDiff diff, ct)`: default interface method calls the old `UpsertStoreGrantAsync` and records no events, so a host with its own store changes nothing. In-memory and EF stores override it. New read interface `ISubscriptionEventQueries` (events of a chain, chain summary).

**Mapping** (the head grant; `OccurredAt` in brackets).
- No stored grant, no chain row: `Started` [`StartedAt ?? ObservedAt`]. New head grant of an ended chain: `Resubscribed` [`StartedAt ?? ObservedAt`], clears `EndedAt`, `EndReason`, `AutoRenewOffAt`. New head grant of an open chain: `PlanChanged` if the product changed, else nothing.
- Stored status `Expired`, `Refunded` or `Revoked` and the snapshot gives access again (App Store resubscribe in one grant): `Resubscribed` [`ObservedAt`], the same clear.
- `ExpiresAt` moved forward while access stays: `Renewed` [the stored `ExpiresAt` = start of the new period]. `Recovered` from `GracePeriod` or `OnHold` with a new period also gives `Renewed`, so a trial that pays after a billing retry converts.
- `AutoRenews` flips: `AutoRenewDisabled` / `AutoRenewEnabled` [`ObservedAt`]; sets `AutoRenewOffAt` on each disable, clears it on enable.
- Product changes: `PlanChanged` [`ObservedAt`]. To `GracePeriod`: `GracePeriodEntered` [stored `ExpiresAt`]. To `OnHold`: `OnHold` [`GracePeriodEndsAt ?? ExpiresAt`]; `OnHold` is a loss of access for the statistics API, not an end of the chain. Back to `Active`: `Recovered` [`ObservedAt`].
- To `Expired`: `Expired` [`GracePeriodEndsAt ?? ExpiresAt`, else `ObservedAt`]; to `Refunded` or `Revoked`: that event [`ObservedAt`]. Each sets `EndedAt` = `OccurredAt` and `EndReason`.

**Atomic write (row lock, diff in the store).** The store reads and writes under one lock per chain, so the diff always uses the exact row that it overwrites. Order: lock the chain row, read the grant, call `diff`, write the grant (the existing `observed_at <` compare-and-set stays), insert the events, update the chain row, commit. A stale snapshot (compare-and-set lost) writes no events.
- PostgreSQL: `INSERT … ON CONFLICT DO NOTHING` on the chain row, then `SELECT … FOR UPDATE`.
- SQL Server: the same with `WITH (UPDLOCK, HOLDLOCK)`. Lock order is always chain row, then grant row; the subject deletion (#70) locks only grants, so no new deadlock cycle.
- SQLite: one writer for each database; the store opens its own transaction with `BEGIN IMMEDIATE`. In a host transaction it relies on the host transaction.
- EF stores join the host transaction; without one they open their own through `Database.CreateExecutionStrategy()`. A grant never commits without its events and chain row.
- In-memory: the existing `lock (sync)` covers read, diff and all three writes.

**Idempotency.** Same state as the stored grant gives an empty diff, so a redelivery writes nothing. Backstop: unique `(store, chain_id, type, occurred_at)`, insert-or-ignore.

**Existing grants.** The new grant columns are null after the upgrade. Null is "unknown": it gives no flip, offer or plan event; the first write fills it. A stored grant without `ChainId` gets `ChainId` (rule above) and a chain row with `IsLegacy = true`, `StartedAt` = grant `StartedAt` or null, and no `Started` event. The statistics API counts a legacy chain in the churn denominator when its grant gave access at the period start, and never as a new subscription.

**Tests.** Store contract suites (in-memory + 3 providers): the mapping table, Google replacement and resubscribe in one chain, App Store resubscribe, superseded grant gives no end event, redelivery, stale snapshot, two parallel snapshots of one chain (one event each, no lost flip), host rollback removes grant + events, legacy grant. Mapper tests for `IsFreeTrial`. Service tests for each store's snapshot shape.

**Open questions.** (1) Stripe: a new subscription of the same customer after a cancellation is a new chain (no link in Stripe data). Keep that, or let the host pass a link? (2) Must a refund or revoke of a superseded (non-head) Google grant record an event, for revenue reports later?

## Appendix: files and upgrade

**Files / data.** Core: records, `SubscriptionEventDiff`, `ISubscriptionEventQueries`, `EntitlementService.Apply.cs`, `InMemoryEntitlementStore`, `SubscriptionSnapshot.IsFreeTrial`. Store packages: map `IsFreeTrial` (three mappers). EF core: `subscription_events`, `subscription_chains`, five new `store_grants` columns. Providers: lock and insert-or-ignore SQL. `PublicAPI.Unshipped.txt`, CHANGELOG, README, host guide, ADR-0010 (amends ADR-0006 and 0007).

**Upgrade for hosts.** The package ships no migrations (ADR-0007). The host adds one migration: two new tables and five nullable columns, no data change. README and CHANGELOG give the steps; each provider's tests check the schema created from the model.
