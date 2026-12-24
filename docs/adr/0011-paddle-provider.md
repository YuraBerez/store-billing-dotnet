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

## Consequences

- `StoreBilling.Paddle` has no dependency outside `Microsoft.Extensions.*` and stays
  `IsAotCompatible`.
- We maintain the models for the fields we read. Models are tolerant: unknown fields are ignored.
- A host with a skewed clock fails every webhook with the 5-second default. The guide says to keep
  NTP and to raise the tolerance only when needed.
- The package grows in three parts (issue #77): webhook verification and options (this ADR's
  first part), then the API client, mapper, verifier and DI, then the notification parser,
  adjustments, recovery and the guide.
