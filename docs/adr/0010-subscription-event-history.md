# ADR-0010: Subscription event history in the entitlements store

Status: ACCEPTED; amends [ADR-0006](0006-entitlements-optional-stateful-layer.md) and [ADR-0007](0007-ef-core-storage-in-host-dbcontext.md)
Date: 2026-12-13

## Context

A host wants to count new subscriptions, renewals, cancellations, churn and trial-to-paid
conversions. The store grants keep only the newest snapshot of each subscription, so the past
changes are lost. Hosts feed snapshots, not notifications, into `IEntitlementService` (a
notification is a trigger), so the history must come from snapshots. The three stores also
identify one subscription differently over time:

- App Store: the original transaction ID does not change after a resubscribe, an upgrade or a
  downgrade.
- Google Play: each upgrade, downgrade or resubscribe gives a new purchase token, with
  `linkedPurchaseToken` to the old one.
- Stripe: the subscription ID does not change after a plan change; a new subscription after a
  cancellation has no link to the old one.

## Options

1. Record the notifications. A host that refreshes or reconciles has no notification, and each
   store has its own notification types.
2. Record the difference between the stored grant and the newer snapshot, in the store, in the
   same atomic step as the compare-and-set of the grant.
3. Let each host compute the history from its own audit data.

## Decision

Option 2.

- **Chain.** One `SubscriptionChain` row for each subscription of one subject, from its first start
  to its final end. The chain ID is the store key of its first grant. App Store: the original
  transaction ID. Stripe: the subscription ID. Google Play: a new token joins the chain of its
  linked grant only when that grant still gives access at the snapshot `ObservedAt` (status
  `Active` or `GracePeriod`, chain not ended, end time `GracePeriodEndsAt ?? ExpiresAt` later than
  `ObservedAt`). Else the new token starts a new chain. So a Google upgrade or crossgrade is one
  chain with `PlanChanged`, and a Google return after the end is a new subscription. An App Store
  return is `Resubscribed` in the same chain. The chain keeps its head store key (the newest
  grant); only snapshots of the head record events.
- **Events.** An append-only `SubscriptionEvent` for each change: `Started`, `Renewed`,
  `Resubscribed`, `AutoRenewDisabled`, `AutoRenewEnabled`, `PlanChanged`, `GracePeriodEntered`,
  `OnHold`, `Recovered`, `Expired`, `Refunded`, `Revoked`. One pure function in the entitlements
  package holds the rule for all stores. Only subscriptions record events. A unique key
  `(chain, type, occurred_at)` makes a redelivery write nothing.
- **Atomic write.** `IEntitlementStore.ApplyStoreGrantAsync` locks the chain row (for a Google
  link: the linked chain first), reads the grant, computes the difference, writes the grant with
  the existing compare-and-set, inserts the events and updates the chain row. A write that the
  compare-and-set rejects records nothing. The default body of the new member calls
  `UpsertStoreGrantAsync`, so a host store compiles and records no history.
  - PostgreSQL: `INSERT … ON CONFLICT DO NOTHING`, then `SELECT … FOR UPDATE`.
  - SQL Server: insert if missing, then `SELECT … WITH (UPDLOCK, HOLDLOCK, ROWLOCK)`.
  - SQLite: one writer for each database; the store's own transaction is `BEGIN IMMEDIATE`. A host
    transaction must also be `BEGIN IMMEDIATE` (the default of `Database.BeginTransaction`).
  - In memory: the lock of the store covers the whole step.
- **Query-time end.** A superseded grant is not refreshed (`ListStoreGrantsToRefreshAsync` skips
  it). When a Google token returns after the old end and the old grant never got its end
  snapshot, no snapshot ends the old chain. `ISubscriptionEventQueries.FindSubscriptionChainAsync`
  therefore returns an open chain whose head grant gives access only until a time in the past as
  ended at that time. A statistics query uses the same rule.
- **Existing grants.** No backfill. The new grant columns are null after the upgrade, and null is
  "unknown": it gives no flip or plan event. The first write gives an old grant a legacy chain
  (`IsLegacy`, no `Started` event).
- **Schema.** Two new tables (`subscription_chains`, `subscription_events`) and five nullable
  columns on `store_grants` (`chain_id`, `auto_renews`, `offer_type`, `is_free_trial`,
  `started_at`). The packages still ship no migrations (ADR-0007); the host adds one. An event row
  keeps the ID of its chain row, so the unique key stays below the SQL Server index key limit.
- `SubscriptionSnapshot.IsFreeTrial` is new: a paid introductory price is `Introductory` but not a
  free trial, so trial-to-paid counts only free trials.

## Consequences

- A store write of a subscription is now a transaction with a chain lock, not one statement. Two
  snapshots of one chain wait for each other; snapshots of other chains do not.
- The stores count a return differently: an App Store return is a `Resubscribed` event, a Google
  Play return after the end is a new chain (a new subscription), and a Stripe return is a new
  chain. Statistics show this difference.
- A host store that implements `IEntitlementStore` itself gets no history until it overrides
  `ApplyStoreGrantAsync` and implements `ISubscriptionEventQueries`.

## Links

- Plan: [docs/plans/subscription-events.md](../plans/subscription-events.md)
