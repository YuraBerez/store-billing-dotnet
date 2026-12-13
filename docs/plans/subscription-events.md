# Plan: subscription event history

Status: IMPLEMENTED. ADR: [0010](../adr/0010-subscription-event-history.md). Issue: tracked outside this repo.
Consumer: a later statistics API and admin tools that count new, renewed, reactivated and ended subscriptions.

## Implementation plan

**Approach.** Hosts feed snapshots, not notifications, into `IEntitlementService` (the guide: a notification is a trigger). Events come from the difference between the stored grant, its chain and the new snapshot. One pure function `SubscriptionEventDiff.Compute(stored, chain, incoming)` in core holds the rule for all stores; the store calls it under a lock (see **Atomic write**). `RawType` stays out of the rule. History starts at the release; no backfill. Only `GrantKind.Subscription` records events; a purchase (`GrantKind.Purchase`) records none.

**Chain identity.** A chain is one subscription of one subject, from its first start to its final end. `store_grants` gets `ChainId`, set on the first write and never changed.
- App Store: the original transaction ID (= `StoreKey`). A resubscribe, an upgrade, a downgrade and a crossgrade in the same subscription group keep it.
- Google Play: a new token joins the chain of the grant at `LinkedPurchaseToken` only when that old grant still gives access at the link time (rule below). Else it starts a new chain with its own token as `ChainId`: a return after the end is a new subscription, and the old chain stays ended. A link to a grant that is not stored also starts a new chain (logged). There is no `Resubscribed` for Google. The store decides once, on the first write of the new grant; a redelivery keeps the stored `ChainId`.
- **Still gives access** (Google link): under the lock of the linked grant's chain, the stored old grant has `Status` `Active` or `GracePeriod`, the chain `EndedAt` is null, and its end time is later than the new snapshot `ObservedAt`. End time = `GracePeriodEndsAt ?? ExpiresAt`. `OnHold`, `Paused`, `Pending`, `Unknown` and the three ended statuses give no access. The check uses the snapshot `ObservedAt`, never the server clock, so a replay gives the same answer.
- Link before the old end event: the stored status is still `Active` but the end time is not later than `ObservedAt`, so no access: new chain. The old chain gets its `Expired` later from its own snapshot (it is still the head of its chain). Link after the old end event: the stored status is ended: new chain. Link before the old end time: join. An upgrade makes the old token a non-head grant of the same chain, so its later expiry records nothing.
- Stripe: the subscription ID. A plan change keeps it. Stripe gives no link between two subscriptions, so a new subscription after a cancellation is a new chain (open question 1).
- The chain row keeps `HeadStoreKey`: the newest grant of the chain. A new grant of the chain becomes the head. Snapshots of a grant that is not the head update the grant but record no events. So a superseded Google token of an upgrade that expires gives no end event (its end is the replacement, not churn); `MarkSupersededAsync` records nothing.

**Contracts** (`StoreBilling.Entitlements`).
- `SubscriptionEvent` (append-only record): `Store`, `Environment`, `ChainId`, `Type`, `OccurredAt`, `ObservedAt`, `OfferType`, `IsFreeTrial`, `AutoRenews`, `ExpiresAt`, `ProductId`, `EndReason?`.
- `SubscriptionEventType`: `Started`, `Renewed`, `Resubscribed`, `AutoRenewDisabled`, `AutoRenewEnabled`, `PlanChanged`, `GracePeriodEntered`, `OnHold`, `Recovered`, `Expired`, `Refunded`, `Revoked`.
- `SubscriptionChain` (one row for each chain): `ChainId`, `Store`, `Environment`, `HeadStoreKey`, `StartedAt`, `FirstOfferType`, `FirstIsFreeTrial`, `AutoRenewOffAt`, `EndedAt`, `EndReason` (`Cancelled` = expired with auto-renew off, `BillingFailure` = expired with auto-renew on, `Refunded`, `Revoked`, `Other`), `LastEventAt`, `IsLegacy`.
- `SubscriptionSnapshot.IsFreeTrial` (new, default `false`): App Store `offerDiscountType = FREE_TRIAL`, Google Play offer phase `freeTrial`, Stripe status `trialing`. A paid introductory price is `Introductory` but not a free trial, so trial to paid counts only free trials.
- `StoreGrant` gets `ChainId`, `AutoRenews?`, `OfferType?`, `IsFreeTrial?`, `StartedAt?`; the new records and `StoreGrant` mask the store key and `ChainId` in `PrintMembers`, the same as `StoreGrant.cs:86-104` (a Google chain ID is a purchase token).
- `IEntitlementStore.ApplyStoreGrantAsync(StoreGrant incoming, string? linkedStoreKey, SubscriptionEventDiff diff, ct)` (the store resolves the chain inside its lock with the pure `ChainResolver.Resolve(incoming, linkedGrant, linkedChain)`): default interface method calls the old `UpsertStoreGrantAsync` and records no events, so a host with its own store changes nothing. In-memory and EF stores override it. New read interface `ISubscriptionEventQueries` (events of a chain, chain summary).

**Mapping** (the head grant; `OccurredAt` in brackets).
- New chain (no chain row, including a Google return after the end): `Started` [`StartedAt ?? ObservedAt`]. New head grant of an open chain (Google upgrade or crossgrade): `PlanChanged` if the product changed, else nothing.
- Stored status `Expired`, `Refunded` or `Revoked` and the snapshot gives access again (App Store resubscribe in one grant; the only source of `Resubscribed`): `Resubscribed` [`ObservedAt`], clears `EndedAt`, `EndReason`, `AutoRenewOffAt`.
- `ExpiresAt` moved forward while access stays: `Renewed` [the stored `ExpiresAt` = start of the new period]. `Recovered` from `GracePeriod` or `OnHold` with a new period also gives `Renewed`, so a trial that pays after a billing retry converts.
- `AutoRenews` flips: `AutoRenewDisabled` / `AutoRenewEnabled` [`ObservedAt`]; sets `AutoRenewOffAt` on each disable, clears it on enable.
- Product changes: `PlanChanged` [`ObservedAt`]. To `GracePeriod`: `GracePeriodEntered` [stored `ExpiresAt`]. To `OnHold`: `OnHold` [`GracePeriodEndsAt ?? ExpiresAt`]; `OnHold` is a loss of access for the statistics API, not an end of the chain. Back to `Active`: `Recovered` [`ObservedAt`].
- To `Expired`: `Expired` [`GracePeriodEndsAt ?? ExpiresAt`, else `ObservedAt`]; to `Refunded` or `Revoked`: that event [`ObservedAt`]. Each sets `EndedAt` = `OccurredAt` and `EndReason`.

**Atomic write (row lock, diff in the store).** The store reads and writes under one lock per chain, so the diff always uses the exact row that it overwrites. Order: lock the chain row (for a Google link: the linked grant's chain row first, then the new chain row; links point only to older tokens, so the order has no cycle), read the grant, call `diff`, write the grant (the existing `observed_at <` compare-and-set stays), insert the events, update the chain row, commit. A stale snapshot (compare-and-set lost) writes no events.
- PostgreSQL: `INSERT … ON CONFLICT DO NOTHING` on the chain row, then `SELECT … FOR UPDATE`.
- SQL Server: the same with `WITH (UPDLOCK, HOLDLOCK)`. Lock order is always chain row, then grant row; the subject deletion (#70) locks only grants, so no new deadlock cycle.
- SQLite: one writer for each database; the store opens its own transaction with `BEGIN IMMEDIATE`. In a host transaction it relies on the host transaction.
- EF stores join the host transaction; without one they open their own through `Database.CreateExecutionStrategy()`. A grant never commits without its events and chain row.
- In-memory: the existing `lock (sync)` covers read, diff and all three writes.

**Idempotency.** Same state as the stored grant gives an empty diff, so a redelivery writes nothing. Backstop: unique `(store, chain_id, type, occurred_at)`, insert-or-ignore.

**Existing grants.** The new grant columns are null after the upgrade. Null is "unknown": it gives no flip, offer or plan event; the first write fills it. A stored grant without `ChainId` gets `ChainId` (rule above) and a chain row with `IsLegacy = true`, `StartedAt` = grant `StartedAt` or null, and no `Started` event. The statistics API counts a legacy chain in the churn denominator when its grant gave access at the period start, and never as a new subscription.

**Tests.** Store contract suites (in-memory + 3 providers): the mapping table, Google upgrade in one chain, Google new token after the end = new chain, link before and after the old end event, link when the old grant is `OnHold`, App Store resubscribe in one chain, superseded grant gives no end event, redelivery, stale snapshot, two parallel snapshots of one chain (one event each, no lost flip), host rollback removes grant + events, legacy grant. Mapper tests for `IsFreeTrial`. Service tests for each store's snapshot shape.

**Query-time end.** A Google return after the end supersedes the old token (`SupersedeLinkedAsync` checks only that the new grant gives access), and `ListStoreGrantsToRefreshAsync` skips superseded grants. So when the old grant never got its end snapshot, no refresh ends its chain. Rule: an open chain whose head grant gives access only until a time in the past (`GracePeriodEndsAt ?? ExpiresAt` of an `Active` or `GracePeriod` head) counts as ended at that time, with the end reason of an expiry. `ISubscriptionEventQueries.FindSubscriptionChainAsync` applies it, and the statistics API must apply it too. Contract test: a Google link after the old end time, with no old snapshot after it.

**Resolved questions.** (1) Stripe: a new subscription after a cancellation stays a new chain (no link in Stripe data); a known limit. (2) A superseded (non-head) Google grant records nothing. (3) No sweep: the query-time end above. SQLite in a host transaction: the host starts it with `BEGIN IMMEDIATE` (host guide).

## Appendix: files and upgrade

**Files / data.** Core: records, `SubscriptionEventDiff`, `ISubscriptionEventQueries`, `EntitlementService.Apply.cs`, `InMemoryEntitlementStore`, `SubscriptionSnapshot.IsFreeTrial`. Store packages: map `IsFreeTrial` (three mappers). EF core: `subscription_events`, `subscription_chains`, five new `store_grants` columns. Providers: lock and insert-or-ignore SQL. `PublicAPI.Unshipped.txt`, CHANGELOG, README, host guide, ADR-0010 (amends ADR-0006 and 0007). The statistics docs (README, host guide) state the effect: a Google user who returns after the end counts as a new subscription, not a return; an App Store return counts as `Resubscribed`.

**Upgrade for hosts.** The package ships no migrations (ADR-0007). The host adds one migration: two new tables and five nullable columns, no data change. README and CHANGELOG give the steps; each provider's tests check the schema created from the model.
