# ADR-0008: Stripe through an own REST client

Status: ACCEPTED
Date: 2026-12-04

## Context

The Stripe package reads subscriptions, Checkout Sessions, PaymentIntents, disputes and events,
and verifies webhook signatures. It does not create objects: the host creates Checkout Sessions
with its own Stripe integration. Stripe publishes `Stripe.net` (53.2.0 on 2026-11-19):

- It depends on `Newtonsoft.Json` on every target, which uses reflection. The package could not be
  marked AOT-compatible.
- A new major ships about every half year, and fixes ship only on the latest major. Many hosts
  already use `Stripe.net` to create sessions. A pin in the library forces the major of the host
  (a diamond conflict).
- Each release pins the API version that was current at its release, so the host and the library
  must agree on one version.
- It has its own HTTP handling and retries (two by default), not `IHttpClientFactory`.

## Options

1. `Stripe.net` as a dependency.
2. An own small REST client with source-generated `System.Text.Json` models (the ADR-0005
   precedent), and the webhook HMAC with the .NET base library.

## Decision

Option 2. The library sends only GET requests with its own `Stripe-Version` header
(`StripeOptions.ApiVersion`, default `StripeApiVersion.Default`), independent of the host's
`Stripe.net` version and of the account default version. The webhook signature (HMAC-SHA256 over
`{t}.{raw body}`, any matching `v1`, `CryptographicOperations.FixedTimeEquals`, a timestamp window
checked after the signature) uses `IncrementalHash` from the base library.

## Consequences

- `StoreBilling.Stripe` has no dependency outside `Microsoft.Extensions.*` (ADR-0003) and stays
  `IsAotCompatible`, like the core and the App Store package.
- Our public API has no Stripe SDK types.
- We maintain the models for the fields we read. Models are tolerant: unknown fields are ignored,
  and a field with an unexpected JSON type reads as missing. A change of the pinned API version is
  a minor release after a check of the Stripe changelog.
- Webhook payloads use the account API version, not the pin. The parser reads only IDs and stable
  keys from them, and the state always comes from a fresh API read.
- Hosts configure HTTP through `IHttpClientFactory`; the library adds no hidden retries.

## Links

- https://docs.stripe.com/webhooks/signature
- https://docs.stripe.com/api/versioning
- https://github.com/stripe/stripe-dotnet
- [Stripe plan](../plans/stripe.md), section 6
