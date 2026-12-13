# ADR-0006: Entitlements as an optional stateful layer

Status: ACCEPTED; amended by [ADR-0010](0010-subscription-event-history.md) (subscription event history)
Date: 2026-12-04

## Context

ADR-0001 keeps the library stateless: hosts own storage and entitlement rules. In practice every
host writes the same access rules from the host integration guide (account token check, grant
from the product IDs of the snapshot, newest snapshot wins, refunds remove access at once,
supersede after an upgrade). Some of these rules, mainly the compare-and-set on the newest
snapshot, are easy to get wrong. Admin tools also need one shared model of products,
entitlements, features and manual grants.

A catalog that maps a Google Play base plan or a Stripe price to an entitlement cannot do this
from `SubscriptionSnapshot.ProductIds` alone. An order key is also necessary to keep the newest
snapshot of one subscription.

## Options

1. Keep the library stateless. Every host writes the access rules and the storage.
2. Add state to the core and the store packages (a store of grants next to the verifiers).
3. Keep the core and the store packages stateless. Add optional packages
   (`StoreBilling.Entitlements`, `StoreBilling.Entitlements.EntityFrameworkCore`) that keep state
   only through a storage contract that the host selects.

## Decision

Option 3.

- `StoreBilling`, `StoreBilling.AppStore` and `StoreBilling.GooglePlay` stay stateless
  (ADR-0001 stays valid for them).
- `StoreBilling.Entitlements` holds the catalog (product → entitlement → feature), the grants
  and the access rules. It keeps state only through `IEntitlementStore` and the catalog store
  that the host registers. It ships in-memory stores for tests and small hosts.
- `StoreBilling.Entitlements.EntityFrameworkCore` puts the storage model into the host's own
  `DbContext` ([ADR-0007](0007-ef-core-storage-in-host-dbcontext.md)).
- The core gets additive members that the catalog and the ordering need:
  `LineItem.PlanId`, `LineItem.ExpiresAt`, `SubscriptionSnapshot.LineItems` and `ObservedAt` on
  both snapshots. The store packages fill them. `ObservedAt` is the clock time just before the
  store API call that returns the state (a lower bound of the time the store built it), or the
  signed date of a signed App Store notification. One rule for both stores: a refund notification
  that the store signs while a verify call is in flight is newer than the verify result. The mappers stay pure; the
  verifiers and the notification parsers set `ObservedAt`.

This ADR amends ADR-0001 (a note, not a replacement) and ADR-0003 (the allowed dependencies of
the two new packages).

## Consequences

- A host that does not reference `StoreBilling.Entitlements` sees no change in behavior: the new
  core members are additive.
- Record equality of `SubscriptionSnapshot` and `PurchaseSnapshot` now includes `ObservedAt`
  (and `SubscriptionSnapshot.LineItems`, by reference, like `ProductIds`). Two reads of the same
  state are not equal any more. The CHANGELOG states this.
- `ObservedAt` is a local clock value, not a store version. Two hosts with clock skew can store
  the older of two reads for the time of the skew; the next refresh or notification corrects it.
- The entitlements packages do not depend on a store package, so a new store (for example
  Stripe) needs only a new `Store` value and a mapper.
- The project maintains a storage contract and its PostgreSQL implementation.

## Links

- Plan: [entitlements](../plans/entitlements.md)
- [ADR-0001](0001-stateless-library.md), [ADR-0003](0003-dependency-policy.md)
