# ADR-0011: Paddle Billing as a provider with an own REST client

Status: ACCEPTED
Date: 2026-12-24

## Context

Issue #77 asks for a Paddle Billing provider next to the App Store, Google Play and Stripe ones.
Paddle sells web subscriptions and one-time purchases as merchant of record. Like the Stripe
package, the library only reads: the host creates checkouts and transactions with its own Paddle
integration.

Differences from Stripe that the package must handle:

- A webhook has no live flag. The environment comes from the key and the notification destination.
- The signature is `Paddle-Signature: ts=…;h1=…`, HMAC-SHA256 over `{ts}:{raw body}`. Several `h1`
  values can appear during a rotation.
- Paddle libraries accept a timestamp at most 5 seconds from the clock.
- Delivery has no order guarantee, and an event can arrive more than once.
- `subscription.updated` has no `previous_attributes`.
- A refund is an `adjustment` with an approval flow, separate from the transaction.
- `custom_data` can be set by the client in Paddle.js, so an account token is only trusted when the
  host creates the transaction on the server.

## Options

1. A Paddle SDK as a dependency.
2. An own small REST client with source-generated `System.Text.Json` models (the ADR-0005 and
   ADR-0008 precedent), and the webhook HMAC with the .NET base library.

## Decision

Option 2. This keeps the dependency policy (ADR-0003: only `Microsoft.Extensions.*`), keeps the
package AOT-compatible and keeps Paddle types out of our public API. The client sends only GET
requests.

- New package `StoreBilling.Paddle`, new value `Store.Paddle` (appended; a minor change).
- One registration serves one environment, set by `PaddleOptions.Environment`. The API key prefix
  (`pdl_live_` or `pdl_sdbx_`) must match it, and the host follows it (`api.paddle.com` or
  `sandbox-api.paddle.com`). Keys without a `pdl_` prefix are rejected.
- `PaddleWebhookVerifier` checks the signature first and the timestamp second. The default window
  is 5 seconds, configurable up to 1 hour; 0 is not allowed. It makes no network call.
- `past_due` maps to `OnHold` (no access). The library reports facts; the host decides any grace
  policy on top of them.
- The first `transaction.completed` of a subscription maps to `Unknown`, because
  `subscription.activated` already reports the start.
- The "other payment providers" non-goal in the architecture text now reads "other than Stripe and
  Paddle". Another provider needs its own ADR.

## Event mapping

`PaddleNotificationParser.Parse` maps without a network call (as the Stripe parser does); the state
comes later from the API client. `NotificationId` is the event ID. `RawSubtype` is the adjustment
`action` or the transaction `origin`. `Status`, `AdjustmentType` and `ScheduledChangeAction` are on
the notification, so a host can tell a pending or partial refund (`Unknown`) from the rest. An event
whose `data` has no valid `id` is `Unknown` for every type.

| Paddle event | Kind |
|---|---|
| `subscription.created` | `Unknown` (the state can still be unpaid) |
| `subscription.trialing` | `SubscriptionPurchased` (the start of a trial subscription) |
| `subscription.activated`, no trial | `SubscriptionPurchased` |
| `subscription.activated`, trial before | `SubscriptionUpdated` (the trial ended and Paddle billed the customer) |
| `subscription.imported` | `Migration` |
| `subscription.updated` | `SubscriptionUpdated`, always; the pending scheduled change is `ScheduledChangeAction` |
| `subscription.past_due` | `SubscriptionOnHold` (Q1: no access) |
| `subscription.paused` / `resumed` / `canceled` | `SubscriptionPaused` / `SubscriptionRecovered` / `SubscriptionExpired` |
| `transaction.completed`, no subscription | `PurchaseCompleted` |
| `transaction.completed`, `origin = subscription_recurring` | `SubscriptionRenewed` |
| `transaction.completed`, `origin = subscription_charge` | `PurchaseCompleted` (a one-off paid charge on a subscription) |
| `transaction.completed`, other origin of a subscription | `Unknown` (Q4: the start is `trialing` or `activated`; a proration payment is `subscription.updated`) |
| `transaction.past_due` | `SubscriptionRenewalFailed` (subscription), else `Unknown` |
| `transaction.payment_failed` | `SubscriptionRenewalFailed` (subscription), else `PurchaseCanceled` |
| `transaction.canceled` | `PurchaseCanceled` |
| other `transaction.*` | `Unknown` |
| adjustment `refund`, `approved`, type `full` | `Refunded` |
| adjustment `refund` or `chargeback`, `approved`, type `partial` or another type | `Unknown` (a partial amount keeps the state; one rule for both actions) |
| adjustment `refund`, `rejected` | `RefundDeclined` |
| adjustment `refund`, `pending_approval` | `Unknown` (wait for `adjustment.updated`) |
| adjustment `chargeback`, `approved`, type `full` | `Refunded` |
| adjustment `chargeback_warning`, `approved` | `RefundReviewRequested` (any type) |
| adjustment `chargeback_reverse` or `chargeback_warning_reverse`, `approved` | `RefundReversed` |
| adjustment `credit`, `credit_reverse`, any other action or status, or status `reversed` on the original | `Unknown` |

Checked in the Paddle docs on 2026-12-24 (adjustments API reference and the guide "Refund or credit a
transaction"): the actions are `credit`, `refund`, `chargeback`, `chargeback_warning`,
`chargeback_reverse`, `chargeback_warning_reverse` and `credit_reverse`; the statuses are
`pending_approval`, `approved`, `rejected` and `reversed`; the adjustment `type` is `full` or `partial`.
`adjustment.created` fires on creation and `adjustment.updated` when the status changes (for example
approval or rejection of a refund).

### Idempotency of refund kinds

Both `adjustment.created` and `adjustment.updated` go through the same mapping, and the docs do not say
that `updated` never repeats a status. A refund auto-approved at creation, or any later update of an
approved adjustment, can give a second `Refunded` or `RefundReversed` under a different event ID. So the
idempotency key of a refund kind is the adjustment ID (`EntityId`) plus `Kind`, not the event ID. The
event ID still deduplicates redeliveries of the same event.

A chargeback reversal is a new adjustment with action `chargeback_reverse` (or `chargeback_warning_reverse`),
so it arrives as `adjustment.created`; Paddle also sets the original adjustment to `reversed`. The original
stays `Unknown`, so the reversal is not reported once for each of the two adjustments. The docs do not say
which event type announces a reversal, so the mapper reads both.

### Trials (verified)

The Paddle docs say `subscription.trialing` "occurs when a subscription enters trial period" and
`subscription.activated` "typically follows when the trial ends and Paddle has successfully billed the
customer" (checked 2026-12-24). So a trial subscription gets `trialing` at the start and `activated` at
the end of the trial. To avoid two starts, `trialing` is the start (`SubscriptionPurchased`) and an
`activated` that follows a trial is `SubscriptionUpdated`. The first bill of the converted trial is a
`transaction.completed` with origin `subscription_recurring`, which is `SubscriptionRenewed`. A trial is
recognized from the payload: an item has `trial_dates`, or `first_billed_at` is at least one hour after
`started_at` (the docs say `started_at` can differ from `first_billed_at` after a trial). The docs do not
say whether `trial_dates` stays set after the trial, so the second rule is the fallback. If both fail, a
host sees a second `SubscriptionPurchased` for the same subscription ID: make a start idempotent by
`SubscriptionId` (and `Kind`) as well.

### Scheduled changes

`subscription.updated` has no previous values, so the library cannot tell the update that set a scheduled
cancel from a later update while it is pending. A level kind such as `SubscriptionRenewalDisabled` would
repeat under new event IDs. So the kind is always `SubscriptionUpdated`. The removal of a scheduled change
(`scheduled_change` becomes null) is also a plain update: there is no renewal-enabled signal. Read
`ScheduledChangeAction` (a level), or read the state with the API client, and compare with your stored
state to find the change.

## Verifier and state

`PaddleVerifier` is an `IStoreVerifier` (also keyed by `Store.Paddle`), so `CompositeSubscriptionVerifier`
dispatches Paddle proofs. `VerifySubscriptionAsync` takes `sub_…` or the `txn_…` of a subscription;
`VerifyPurchaseAsync` takes the `txn_…` of a one-time transaction. `GET` requests only; no retry in the
client (the host adds a resilience handler; a 429 carries `Retry-After`, and Paddle blocks the IP address for
60 seconds).

| Paddle subscription | `SubscriptionStatus` |
|---|---|
| `active`, `trialing` | `Active` (`IsFreeTrial` for `trialing`); `ExpiresAt` is the end of the current period, or the effective time of a scheduled cancel when it is earlier |
| `past_due` | `OnHold` (Q1: no access, no grace end) |
| `paused` | `Paused`; `ExpiresAt` is `paused_at` |
| `canceled` | `Expired`; `Refunded` or `Revoked` when the latest completed transaction has an approved full refund or chargeback; `ExpiresAt` is `canceled_at` |

- `AutoRenews` is true for `active`, `trialing` and `past_due` without a scheduled cancel or pause.
- A refund of a live subscription changes nothing (as for Stripe): the host cancels the subscription in Paddle.
- A one-time transaction: `completed` is `Purchased` (`Refunded` after an approved full refund or chargeback);
  `draft`, `ready`, `billed`, `paid` and `past_due` are `Pending`; `canceled` is `Canceled`.
- `Price` is the list price of one item (before tax and discounts), in major units. The decimals come from
  "Supported currencies" in the Paddle docs (checked 2026-12-24), which lists 33 payment currencies: CLP, JPY,
  KRW and VND have 0 decimals; ARS, AUD, BRL, CAD, CHF, CNY, COP, CZK, DKK, EUR, GBP, HKD, HUF, ILS, INR, MXN,
  NOK, NZD, PEN, PLN, RUB, SEK, SGD, THB, TRY, TWD, UAH, USD and ZAR have 2. A test pins every code. A currency
  that is not listed gives no price (no guess).
- `ExpiresAt` of an `Expired`, `Refunded` or `Revoked` subscription is `canceled_at`, which is when the cancel was
  used; a scheduled cancel can end later. It is not the end of paid access. An `active` or `trialing`
  subscription with no end time (no period, no trial end, no next bill date, no scheduled cancel) is `Unknown`:
  a missing field never means unlimited access.
- The account token is `custom_data[AccountTokenCustomDataKey]` of the subscription on every entry point. A
  `txn_…` proof also reads the transaction: a different token, or a token that only the transaction has, gives
  `null` (no grant; log events 3001 and 3002). A client can set `custom_data` in Paddle.js: create the
  transaction on the server.
- Event lookup. Paddle has no read-by-ID call, and the `filter` of `GET /events` matches IDs in the event payload,
  not the event's own ID, so the library does not use it. An event ID is a ULID: `FindEventAsync` reads the
  time from the first 10 characters, lists from five minutes before it, oldest first, and pages by the last
  event ID until the exact ID matches, or a later ID shows that it is not there. An ID that is not a ULID is
  searched from 90 days back. `GetEventAsync` returns `null` for an event that is not in the stream (permanent:
  dead-letter it). It resolves the current state: a subscription (also for a transaction or an adjustment of a
  subscription) or a one-time transaction. An entity that is gone (404) or is not what the event says gives a
  notification without state (log event 4002). A transient failure (429, 5xx, network, timeout) or a key problem
  throws `StoreApiException`: the worker retries or the host fixes its configuration.
- Entitlements need no change: a Paddle snapshot grants by product and price, like the others.

## Consequences

- `StoreBilling.Paddle` has no dependency outside `Microsoft.Extensions.*` and stays
  `IsAotCompatible`.
- We maintain the models for the fields we read. Models are tolerant: unknown fields are ignored.
- A host with a skewed clock fails every webhook with the 5-second default. The guide says to keep
  NTP and to raise the tolerance only when needed.
- The package grows in three parts (issue #77): webhook verification and options (this ADR's
  first part), then the API client, mapper, verifier and DI, then the notification parser,
  adjustments, recovery and the guide.
