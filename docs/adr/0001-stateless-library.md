# ADR-0001: The library is stateless

Status: ACCEPTED
Date: 2026-12-03

## Context

Backends store purchases and entitlements in very different ways (SQL, document stores, caches). A library that persists data would force one model on every host.

## Decision

StoreBilling never stores purchases, users or notifications. It verifies data, calls the store APIs and returns store-neutral models. The only state is in-memory caches of certificates and of Google access tokens. A cache of signed API tokens is allowed but not required: the App Store adapter makes a new JWT for each request, as Apple recommends, and keeps no token cache. Every `StoreNotification` carries a `NotificationId` so that the host can deduplicate.

## Consequences

- Hosts own storage, entitlement rules and idempotency.
- The library is easy to test and safe to run on many instances.
- An optional storage package can come later without breaking the core.

## Amendment (2026-12-04, ADR-0006)

This decision stays valid for `StoreBilling`, `StoreBilling.AppStore` and
`StoreBilling.GooglePlay`. The optional packages `StoreBilling.Entitlements` and
`StoreBilling.Entitlements.EntityFrameworkCore` keep state, but only through a store that the
host selects ([ADR-0006](0006-entitlements-optional-stateful-layer.md)).
