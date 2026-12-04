# Plan: Stripe provider (web subscriptions and one-time purchases)

Status: PLAN, round 2. The round 1 review (CHANGES) is addressed: real-shaped Stripe IDs (5.2,
8), a webhook path without API calls (3.2, 5.6, 10), one account-binding order on every path
(5.7), and the entitlements plan text on subscription refunds (11). Q1–Q6 are decisions
(section 13.1). No production code until the plan is approved.
Issue: #38. Related: #37 (entitlements; its plan, section 7, already fixes the Stripe keys:
one-time key = `payment_intent` ID, product → `ProductId`, price → `PlanId`, and the token rule for
tokens that are not UUIDs).
Source of truth: [architecture](../architecture.md), [ADRs](../adr/README.md),
[host integration guide](../guides/host-integration.md), [Google Play plan](google-play.md) (the
style and the decisions that apply to every store), [entitlements plan](entitlements.md). When
this plan must change the architecture text or an ADR, it says so in section 11.

`src/StoreBilling.Entitlements` gets no change from this plan. The entitlements package depends
only on the core, so a new `Store` value and a store package are enough (ADR-0006).

## 1. Scope

In scope:

- New package `StoreBilling.Stripe`: raw models, `StripeWebhookVerifier`, `StripeApiClient`,
  `StripeMapper`, `StripeVerifier`, `StripeNotificationParser`, DI (`AddStripe`), options
  validation, logging.
- Subscriptions (Stripe Billing, created through Checkout or the API) → `SubscriptionSnapshot`.
- One-time payments through Checkout (`mode=payment`, also Payment Links) and through a bare
  PaymentIntent → `PurchaseSnapshot`, keyed by the `payment_intent` ID.
- Refunds and disputes → `Refunded` / `Revoked` (section 5.5).
- Recovery: list events (30 days) and list subscriptions for reconciliation.
- Additive core changes (section 3.1): `Store.Stripe`, `NotificationKind.SubscriptionUpdated`,
  `VerificationFailure.TimestampOutOfTolerance`.
- ADR-0008 (Stripe through an own REST client) and an ADR-0003 amendment.
- Host guide section: web purchases, the webhook endpoint, and the store rules on links to web
  payments.

Out of scope (0.x): creating Checkout sessions, customers, prices or refunds (the host does this
with its own Stripe integration; the library only reads), Stripe Connect (`Stripe-Account`,
events with `account`), organization keys (`sk_org_…`), thin events and event destinations
(Q3), subscription schedules (future phases), usage-based billing and meters, Stripe Tax and
invoices as documents, partial refunds as a state (entitlements out of scope too), quantities in
entitlements, `StoreBilling.AspNetCore` endpoints.

## 2. Stripe protocol facts

Checked on 2026-12-04 from the Stripe docs pages linked in each row. "Unverified" means general
knowledge; the implementer confirms it in the PR that uses it (section 13.3). Facts that the plan review checked are listed in 13.2.

### 2.1 Webhook signatures

Source: <https://docs.stripe.com/webhooks> ("Verify webhook signatures manually"),
<https://docs.stripe.com/webhooks/signature>.

| Fact | Value |
|---|---|
| Header | `Stripe-Signature: t=<unix seconds>,v1=<hex>[,v1=<hex>…][,v0=<hex>]` |
| Use | only `t` and `v1`; ignore `v0` (sandbox only) and every other field, to prevent downgrade attacks |
| Signed payload | `{t}.{raw request body}`: the timestamp, a `.`, then the body bytes without any change |
| Algorithm | HMAC-SHA256, key = the endpoint signing secret (`whsec_…`), hex output |
| Several `v1` values | one per active secret; during a rotation Stripe keeps the old secret active for up to 7 days. Accept when any `v1` matches |
| Compare | constant-time compare |
| Tolerance | Stripe's libraries use 5 minutes by default. `0` disables the recency check: do not allow it. Keep the server clock on NTP |
| Retries | each retry has a new timestamp and a new signature |

### 2.2 Delivery

Source: <https://docs.stripe.com/webhooks>.

- Live mode retries "for up to three days with an exponential back off"; sandbox retries three
  times over a few hours. A manual resend works up to 15 days (Dashboard) or 30 days (CLI).
- "Stripe doesn't guarantee the delivery of events in the order that they're generated." The
  event `created` time has second resolution: do not use it to order or to deduplicate.
- An endpoint can get the same event more than once. Deduplicate on the event ID.
- Answer 2xx fast and do the work asynchronously.
- The API version of an event payload is the account default version at the time of the event
  (or the `api_version` of the webhook endpoint). Events do not change after creation.
- Stripe now recommends thin events for new integrations; snapshot events stay supported (Q3).

### 2.3 API versions, idempotency, rate limits

Sources: <https://docs.stripe.com/api/versioning>, <https://docs.stripe.com/upgrades>,
<https://docs.stripe.com/api/idempotent_requests>, <https://docs.stripe.com/rate-limits>.

| Fact | Value |
|---|---|
| Current version | `2026-11-18.endive` (verified in the plan review) |
| Pin per request | header `Stripe-Version`; without it the account default applies |
| Releases | monthly releases without breaking changes; major releases twice a year (for example `2025-03-31.basil`) |
| Idempotency | header `Idempotency-Key` on POST only; GET and DELETE must not send it. The library sends only GET requests, so it needs no keys |
| Rate limit | 100 requests/s live, 25/s sandbox; 25/s per endpoint; 50 concurrent requests live |
| Over the limit | `429` with `Stripe-Rate-Limited-Reason`; no `Retry-After` is documented; use back-off with jitter. A `429` with `code=lock_timeout` is a lock timeout |

### 2.4 Objects

Sources: <https://docs.stripe.com/api/subscriptions/object>,
<https://docs.stripe.com/changelog/basil/2025-03-31/deprecate-subscription-current-period-start-and-end>,
<https://docs.stripe.com/api/checkout/sessions/object>,
<https://docs.stripe.com/api/payment_intents/object>, <https://docs.stripe.com/api/refunds/object>,
<https://docs.stripe.com/api/disputes/object>.

| Object | Fields the library reads |
|---|---|
| Subscription `sub_…` | `status` (`incomplete`, `incomplete_expired`, `trialing`, `active`, `past_due`, `canceled`, `unpaid`, `paused`), `items.data[]` (`price.id`, `price.product`, `price.unit_amount`, `price.currency`, `quantity`, `current_period_end`), `cancel_at_period_end`, `cancel_at`, `canceled_at`, `ended_at`, `start_date`, `trial_end`, `latest_invoice`, `metadata`, `livemode`, `discounts` |
| Period dates | since `2025-03-31.basil`, `current_period_start` and `current_period_end` are on each subscription item, not on the subscription |
| `incomplete` | the first payment must succeed within 23 hours, else `incomplete_expired` (terminal) |
| `unpaid` | set only when the Dashboard settings select it; Stripe says to revoke access |
| `paused` | no invoices until resumed. Different from `pause_collection`, which leaves `status` unchanged |
| Checkout Session `cs_…` | `mode` (`payment`, `subscription`, `setup`), `status` (`open`, `complete`, `expired`), `payment_status` (`paid`, `unpaid`, `no_payment_required`), `client_reference_id`, `payment_intent`, `subscription`, `metadata`, `line_items` (expandable), `livemode` |
| PaymentIntent `pi_…` | `status` (`requires_payment_method`, `requires_confirmation`, `requires_action`, `processing`, `requires_capture`, `canceled`, `succeeded`), `latest_charge`, `amount`, `currency`, `metadata`, `livemode`, `created` |
| Charge `ch_…` | `amount`, `amount_refunded`, `refunded`, `disputed`, `payment_intent`, `created` (unverified: field names, confirm in PR-B) |
| Refund `re_…` | `status` (`pending`, `requires_action`, `succeeded`, `failed`, `canceled`) |
| Dispute `dp_…` | `status` (`warning_needs_response`, `warning_under_review`, `warning_closed`, `needs_response`, `under_review`, `appeal_needs_response`, `appeal_under_review`, `won`, `lost`, `prevented`) |

### 2.5 Events

Sources: <https://docs.stripe.com/billing/subscriptions/webhooks>,
<https://docs.stripe.com/api/events/types>, <https://docs.stripe.com/api/events/list>,
<https://docs.stripe.com/api/subscriptions/list>.

- Subscription: `customer.subscription.created`, `.updated`, `.deleted`, `.paused`, `.resumed`,
  `.trial_will_end` (3 days before the trial ends).
- Invoice: `invoice.paid`, `invoice.payment_failed`, `invoice.payment_action_required`. On
  `invoice.paid` Stripe says to read the subscription and check that it is `active`.
- Checkout: `checkout.session.completed`, `.async_payment_succeeded`, `.async_payment_failed`,
  `.expired`.
- Refunds and disputes: `charge.refunded` (also partial refunds), `refund.created`,
  `refund.updated`, `refund.failed`, `charge.dispute.created`, `.updated`, `.closed` (status
  `won`, `lost` or `warning_closed`).
- `GET /v1/events`: 30 days back; `type` (with `*`) or `types` (up to 20); `limit` 1–100;
  `starting_after`.
- `GET /v1/subscriptions`: `customer`, `status` (`all`, `ended`, or a status; without it,
  canceled subscriptions are not listed), `limit` 1–100, `starting_after`.

### 2.6 Keys

Source: <https://docs.stripe.com/keys>, <https://docs.stripe.com/keys/restricted-api-keys>.

`sk_live_` / `sk_test_` secret, `rk_live_` / `rk_test_` restricted (per-resource None, Read or
Write), `pk_` publishable (never for a server), `sk_org_` organization. Webhook secrets start with
`whsec_` and are not API keys.

### 2.7 `Stripe.net`

Sources: <https://github.com/stripe/stripe-dotnet>, <https://www.nuget.org/packages/Stripe.net>.

- Latest stable 53.2.0 (2026-11-19); majors 53.0.0 (2026-10-01) and later. New features and fixes
  ship only on the latest major.
- Depends on `Newtonsoft.Json` (≥ 13.0.3) on every target; also `System.Text.Json` on
  `netstandard2.0` and `net462`.
- Strongly typed: each release uses the API version that was current at its release. The README
  says nothing about trimming or AOT.
- Retries up to two times by default (`MaxNetworkRetries`).

## 3. Public API

### 3.1 Core additions (`StoreBilling`, additive)

```csharp
public enum Store { AppStore, GooglePlay, Stripe }          // new: Stripe = 2 (appended)

public enum NotificationKind { /* existing… */ SubscriptionUpdated }   // appended
// "The subscription changed; read the fresh state." Stripe customer.subscription.updated when
// previous_attributes give no more exact kind (section 4).

public enum VerificationFailure { /* existing… */ TimestampOutOfTolerance }   // appended
// The signed timestamp is outside the accepted window (Stripe webhook tolerance).
```

SemVer: all three are new enum members appended at the end. That is a minor change. A host that
does not call `AddStripe` never sees the new values. A host `switch` without a `default` branch
gets a compiler warning (CS8509/CS8524) after the update; the architecture already requires a
`default` branch. The CHANGELOG says this. `PurchaseProof` XML docs get the Stripe token forms.
`SubscriptionSnapshot.PrintMembers` does not hide a Stripe `sub_…` ID (it is not a secret).

### 3.2 `StoreBilling.Stripe` (`src/StoreBilling.Stripe/`)

| # | Layer | Types |
|---|---|---|
| 1 | Raw models (own records, source-generated `System.Text.Json`) | `StripeEvent` (envelope: `id`, `type`, `created`, `livemode`, `api_version`, `account`, `data.object` as a small `StripeEventObject` with ID fields only, `data.previous_attributes` keys), `StripeSubscription`, `StripeSubscriptionItem`, `StripePrice`, `StripeCheckoutSession`, `StripeLineItem`, `StripePaymentIntent`, `StripeCharge`, `StripeDispute`, `StripeList<T>`, `StripeErrorResponse` |
| 2 | Verification | `StripeWebhookVerifier` |
| 3 | API client | `StripeApiClient` (typed `HttpClient`, GET only) |
| 4 | Mapping | `StripeMapper` (static, pure) |
| 5 | Facade | `StripeVerifier : IStoreVerifier`; `IStripeNotificationParser` / `StripeNotificationParser`; `StripeNotification` |

```csharp
public sealed class StripeOptions
{
    public string SecretKey { get; set; } = "";              // rk_live_/rk_test_ (recommended) or sk_live_/sk_test_
    public IList<string> WebhookSecrets { get; } = [];      // whsec_…; two during a rotation
    public TimeSpan WebhookTolerance { get; set; } = TimeSpan.FromMinutes(5);
    public string ApiVersion { get; set; } = StripeApiVersion.Default;   // "2026-11-18.endive"
    public string AccountTokenMetadataKey { get; set; } = "account_token";
    public Uri ApiBaseUrl { get; set; } = new("https://api.stripe.com/");
}

public static class StripeApiVersion { public const string Default = "2026-11-18.endive"; }

public sealed class StripeWebhookVerifier
{
    // Checks the header and the signature; returns the parsed envelope. Throws
    // SignatureVerificationException (MalformedData, InvalidSignature, TimestampOutOfTolerance,
    // EnvironmentNotAccepted, AppIdentityMismatch).
    public StripeEvent Verify(ReadOnlySpan<byte> body, string? signatureHeader);
}

public interface IStripeNotificationParser
{
    // A pushed webhook: raw body bytes + the Stripe-Signature header. Checks the signature and
    // returns the IDs and the kind only. It makes no Stripe API call, so the endpoint can answer
    // 2xx after the inbox write (5.6). Subscription and Purchase are always null here.
    StripeNotification Parse(ReadOnlyMemory<byte> body, string? signatureHeader);
    // The worker step: reads the event by ID from the API (authenticated with the secret key, so
    // no signature), resolves the subscription or the payment, and reads its fresh state.
    Task<StripeNotification> GetEventAsync(string eventId, CancellationToken ct = default);
    // Recovery: events since a time (at most 30 days back), IDs only, no state.
    IAsyncEnumerable<StripeNotification> ListEventsAsync(DateTimeOffset since,
        IReadOnlyCollection<string>? types = null, CancellationToken ct = default);
}

public sealed record StripeNotification : StoreNotification
{
    public required string ObjectType { get; init; }       // "subscription", "invoice", "charge", …
    public required string ObjectId { get; init; }
    public string? ApiVersion { get; init; }               // of the event payload
    public string? SubscriptionId { get; init; }           // sub_… from the payload, or resolved by GetEventAsync
    public string? PaymentIntentId { get; init; }          // pi_… from the payload, or resolved by GetEventAsync
    public SubscriptionSnapshot? Subscription { get; init; }   // GetEventAsync only
    public PurchaseSnapshot? Purchase { get; init; }           // GetEventAsync only
}

public sealed class StripeVerifier : IStoreVerifier
{
    // IStoreVerifier members, plus reconciliation:
    public IAsyncEnumerable<SubscriptionSnapshot> ListSubscriptionsAsync(
        StripeSubscriptionQuery query, CancellationToken ct = default);
}

public sealed record StripeSubscriptionQuery
{
    public string? CustomerId { get; init; }
    public string Status { get; init; } = "all";
    public DateTimeOffset? CreatedAfter { get; init; }
}
```

`StripeNotification` maps the base members: `NotificationId` = event `id` (`evt_…`), `RawType` =
event `type`, `RawSubtype` = `null`, `SentAt` = event `created`, `Environment` = `livemode`. The
record keeps no payload: the payload shape depends on the account API version, and it can carry
personal data (customer email, address). The host keeps the raw body if it needs it.

`StripeApiClient` public methods (raw models, no mapping): `GetSubscriptionAsync`,
`GetCheckoutSessionAsync`, `FindCheckoutSessionAsync(subscriptionId | paymentIntentId)`,
`GetPaymentIntentAsync`, `ListDisputesAsync(paymentIntentId)`, `GetInvoicePaymentAsync`
(section 5.5), `GetEventAsync`, `ListEventsAsync`, `ListSubscriptionsAsync`.

### 3.3 `PurchaseProof` for Stripe

| Call | `Token` | `ProductId` |
|---|---|---|
| `VerifySubscriptionAsync` | `sub_…`, or `cs_…` of a `mode=subscription` session | empty = no check; else must equal a `ProductId` (`prod_…`) or a `PlanId` (`price_…`) of a line item (Q2) |
| `VerifyPurchaseAsync` | `pi_…`, or `cs_…` of a `mode=payment` session | same rule |
| `AcknowledgeAsync` | any | no-op (Stripe has no acknowledgement), like the App Store |

A token with another prefix, or a session of the wrong `mode`, throws
`SignatureVerificationException(MalformedData)` before any other call (no API call for a wrong
prefix). Token length limit: 255 characters, as for Google Play.

## 4. NotificationKind mapping

The kind is a hint for the host, computed from the payload by `Parse` without an API call. The
state is always the fresh snapshot that `GetEventAsync` reads (section 5.6).

| Stripe event | Kind | State read by `GetEventAsync` |
|---|---|---|
| `customer.subscription.created` | `SubscriptionPurchased` | subscription |
| `customer.subscription.updated` | from the old values in `data.previous_attributes` and the new values of the same keys in `data.object`: `status` from `past_due`/`unpaid` to `active` → `SubscriptionRecovered`; to `past_due` → `SubscriptionRenewalFailed`; to `unpaid` → `SubscriptionOnHold`; `cancel_at_period_end` or `cancel_at` now set → `SubscriptionRenewalDisabled`, now cleared → `SubscriptionRenewalEnabled`; a price (or plan) ID or a quantity in `previous_attributes.items.data[]` differs from the current items → `SubscriptionPlanChanged` (since `basil` the item periods change on each renewal, so `items` alone is not a plan change); else `SubscriptionUpdated` | subscription |
| `customer.subscription.deleted` | `SubscriptionExpired` | subscription |
| `customer.subscription.paused` | `SubscriptionPaused` | subscription |
| `customer.subscription.resumed` | `SubscriptionRecovered` | subscription |
| `customer.subscription.trial_will_end` | `SubscriptionUpdated` | subscription |
| `invoice.paid` | `SubscriptionPurchased` when `billing_reason = subscription_create`, else `SubscriptionRenewed` | subscription of the invoice |
| `invoice.payment_failed`, `invoice.payment_action_required` | `SubscriptionRenewalFailed` | subscription of the invoice |
| `checkout.session.completed` | `payment_status` `paid` or `no_payment_required`: `mode=subscription` → `SubscriptionPurchased`, `mode=payment` → `PurchaseCompleted`, `mode=setup` → `Unknown`. `payment_status=unpaid` (a delayed payment method) → `Unknown`: the money is not there yet | subscription or purchase |
| `checkout.session.async_payment_succeeded` | `mode=subscription` → `SubscriptionPurchased`; `mode=payment` → `PurchaseCompleted`; else `Unknown` | subscription or purchase |
| `checkout.session.async_payment_failed` | `PurchaseCanceled` (payment) / `SubscriptionRenewalFailed` (subscription) | subscription or purchase |
| `payment_intent.succeeded` | `PurchaseCompleted` | purchase |
| `payment_intent.payment_failed`, `payment_intent.canceled` | `PurchaseCanceled` | purchase |
| `charge.refunded` | `Refunded` | purchase or subscription (5.5) |
| `refund.failed` | `RefundReversed` | purchase or subscription (5.5) |
| `charge.dispute.created` | `RefundReviewRequested` | purchase or subscription (5.5) |
| `charge.dispute.closed` | `lost` → `Refunded`; `won`, `warning_closed` → `RefundDeclined` | purchase or subscription (5.5) |
| any other type | `Unknown`, raw type kept | none |
| any type whose `data.object` has no valid `id` (for example `invoice.upcoming`) | `Unknown`; the signed event is accepted (2xx), `ObjectId` is `null` | none |

Not handled on purpose: `checkout.session.expired` (nothing was paid), `refund.created` and
`refund.updated` (the docs send them with `charge.refunded`), `charge.dispute.updated`,
`invoice.created` / `finalized` / `upcoming`, `customer.updated`,
`radar.early_fraud_warning.created`. They give `Unknown`.

Fields read from the payload: only IDs and stable keys (`data.object.id`, `data.object.object`,
`customer`, `subscription`, `payment_intent`, `billing_reason`, `mode`, `payment_status`, dispute
`status`, the key names of `previous_attributes`, and the price IDs and quantities of
`items.data[]`). After the signature and the envelope checks, the object shape never rejects an
event: a missing or badly shaped ID reads as `null`. An invoice gives its subscription from
`parent.subscription_details.subscription` (basil and later) or `subscription` (earlier versions);
both paths are read, because the payload version is the account version, not the library pin.

Recommended webhook event list (host guide): the subscription events without `trial_will_end`,
`invoice.paid`, `invoice.payment_failed`, the four Checkout events except `expired`,
`charge.refunded`, `refund.failed`, `charge.dispute.created`, `charge.dispute.closed`. Add the
`payment_intent.*` events only for bare PaymentIntents (no Checkout); with Checkout they repeat
the Checkout events.

## 5. Behavior

### 5.1 `StripeWebhookVerifier`

1. A null or empty header, or a body larger than 1 MiB → `MalformedData`. (Stripe events are
   small; the cap stops a large-body attack before the HMAC.)
2. Parse the header: split on `,`, each part on the first `=`. Take one `t` (integer seconds; two
   `t` values → `MalformedData`) and every `v1` (64 hex characters, else ignored). Ignore `v0` and
   unknown keys. No `t` or no valid `v1` → `MalformedData`.
3. For each secret in `WebhookSecrets`: HMAC-SHA256 over the UTF-8 bytes of `t`, then `.`, then
   the body bytes (no copy of the body as a string). Compare with every `v1` through
   `CryptographicOperations.FixedTimeEquals` on the decoded bytes. No match → `InvalidSignature`.
4. Tolerance after the signature check (an attacker cannot learn the window from an unsigned
   request): `|now − t| > WebhookTolerance` → `TimestampOutOfTolerance`. `now` from
   `TimeProvider`. Future timestamps use the same window.
5. Deserialize the envelope (source-generated). Invalid JSON, or no `id`, `type`, `created`,
   `livemode`, `data.object.id` → `MalformedData`.
6. `livemode` must match the key mode (`_live_` → `true`, `_test_` → `false`) → else
   `EnvironmentNotAccepted`. An `account` field (a Connect event) → `AppIdentityMismatch`.
7. Every rejection logs event 1001 with the failure only.

Replay protection: the signed timestamp limits a replay to the tolerance window; the host
deduplicates on `NotificationId` (the event ID). The library stores nothing (ADR-0001).

### 5.2 `StripeApiClient`

- `Authorization: Bearer <SecretKey>`, `Stripe-Version: <ApiVersion>`, `Accept:
  application/json`, a `User-Agent` with the library name and version. No `Idempotency-Key` (GET
  only).
- Requests (all GET). IDs are checked against `^[a-z]+_[A-Za-z0-9_]+$` (at most 255
  characters) and URL-encoded first. The `_` after the prefix is required: real IDs look like
  `cs_test_a1b2C3…` and `cs_live_…` (API reference, Checkout Session object):

  | Purpose | Request |
  |---|---|
  | Subscription | `/v1/subscriptions/{id}?expand[]=latest_invoice` |
  | Checkout session | `/v1/checkout/sessions/{id}?expand[]=line_items` |
  | Session of a subscription or a payment | `/v1/checkout/sessions?subscription={id}` or `?payment_intent={id}`, `limit=1`, `expand[]=data.line_items` (filters verified in the plan review) |
  | Payment | `/v1/payment_intents/{id}?expand[]=latest_charge` |
  | Disputes of a payment | `/v1/disputes?payment_intent={id}` |
  | Invoice of a payment | `/v1/invoice_payments?payment[type]=payment_intent&payment[payment_intent]={id}` (the `payment` filter verified in the plan review; the response path to the invoice is confirmed in PR-C; section 5.5) |
  | Event | `/v1/events/{id}` |
  | Events | `/v1/events?created[gte]=…&types[]=…&limit=100&starting_after=…` |
  | Subscriptions | `/v1/subscriptions?status=all&limit=100&expand[]=data.latest_invoice&customer=…&created[gte]=…&starting_after=…` |

- Errors, as in `PlayDeveloperApiClient`: 408, 429 and 5xx → transient `StoreApiException`;
  other 4xx → non-transient, `ErrorCode` = Stripe `error.code` (for example `resource_missing`),
  `StatusCode` set. A `Stripe-Should-Retry` header, when present, overrides the transient flag
  (unverified header, PR-B). 401 and 403 are non-transient; the log says "check the key and its
  permissions". Timeout and Polly timeout → transient (the shared rule from #40).
- The client does not retry. GET requests are safe to repeat, so a host resilience handler is safe.
- Each call logs event 2001 (operation name, status, duration, `Request-Id` header) or 2002.
  Never the URI (it holds IDs and the customer filter), the key or a body.

### 5.3 Subscription mapping (`StripeMapper.ToSubscription`)

| Snapshot field | Source |
|---|---|
| `Store`, `Environment` | `Stripe`; `livemode` → `Production` / `Sandbox` |
| `SubscriptionId` | `id` (`sub_…`) |
| `LatestTransactionId` | `latest_invoice.id` (`in_…`) |
| `LinkedPurchaseToken` | `null` (a price change keeps the same subscription) |
| `ProductIds` | distinct `items.data[].price.product` |
| `LineItems` | one per item: `ProductId` = `price.product`, `PlanId` = `price.id`, `Quantity` = `quantity` (default 1), `ExpiresAt` = item `current_period_end`, `OfferId` = `null` |
| `Status` | table below |
| `StartedAt` | `start_date` |
| `ExpiresAt` | `ended_at` when set; else the latest item `current_period_end`; for `trialing` the later of that and `trial_end` |
| `GracePeriodEndsAt` | `past_due` only: `latest_invoice.next_payment_attempt` (unverified field, PR-B) |
| `AutoRenews` | `false` when `cancel_at_period_end`, `cancel_at` set, or the status is terminal; else `true` |
| `RenewalProductId` | `null` (schedules are out of scope) |
| `OfferType` | `trialing` → `Introductory`; a discount on the subscription → `Promotional`; else `None` |
| `Price`, `Currency` | only with exactly one item with a `unit_amount`: `unit_amount × quantity` in major units (zero-decimal currencies from Stripe's list, unverified, PR-B); else `null` |
| `AccountToken` | section 5.7 |
| `Ownership` | `Purchased` |
| `IsAcknowledged` | `true` |
| `RevocationReason` | `None`; set only by `GetEventAsync` (5.5) |
| `ObservedAt` | set by the verifier or `GetEventAsync`, not the mapper (5.6) |

Status:

| Stripe `status` | `SubscriptionStatus` | Reason |
|---|---|---|
| `incomplete` | `Pending` | first payment not done yet |
| `incomplete_expired` | `Expired` | terminal, never paid |
| `trialing` | `Active` | the trial grants access until its end |
| `active` | `Active` | `cancel_at_period_end` → `AutoRenews = false` ("canceled but still active") |
| `past_due` | `GracePeriod` when `next_payment_attempt` is set (Stripe still retries), else `OnHold`; `collection_method = send_invoice` has no `next_payment_attempt`, so always `OnHold` | `GrantsAccess` treats a `null` grace end as "no end", so a grace period always needs a date (Q1) |
| `unpaid` | `OnHold` | Stripe says to revoke access; the subscription can still recover |
| `paused` | `Paused` | no access, no invoices |
| `canceled` | `Expired` | terminal |
| other | `Unknown` | raw status kept on the raw model |

`pause_collection` does not change `status`, so the snapshot stays `Active`; the guide says so.

### 5.4 One-time purchase mapping (`StripeMapper.ToPurchase`)

| Snapshot field | Source |
|---|---|
| `TransactionId` | PaymentIntent `id` (`pi_…`). Only when a `mode=payment` session has no PaymentIntent (a 100 % discount, `no_payment_required`): the session `id` (`cs_…`) |
| `PurchaseToken` | `null`, so the entitlements `StoreKey` is the `pi_…` ID (entitlements plan 5.1, 7). Refund and dispute events carry the `payment_intent`, so later events find the same key |
| `LineItems` | the Checkout session `line_items` (`price.product` → `ProductId`, `price.id` → `PlanId`, `quantity`). A bare PaymentIntent: one item from `metadata.product_id` and `metadata.price_id` when set, else empty (the catalog then maps nothing) |
| `State` | table below |
| `PurchasedAt` | `latest_charge.created` when `succeeded`; else `null` |
| `AccountToken` | section 5.7 |
| `Environment`, `Ownership`, `IsAcknowledged` | `livemode`; `Purchased`; `true` |

| PaymentIntent and charge | `PurchaseState` |
|---|---|
| `requires_*`, `processing` | `Pending` |
| `canceled` | `Canceled` |
| `succeeded`, charge not fully refunded, no lost dispute | `Purchased` (a partial refund stays `Purchased`) |
| `succeeded`, `amount_refunded >= amount` | `Refunded` |
| `succeeded`, a dispute with `status = lost` | `Refunded` |
| other | `Unknown` |

An open dispute (`needs_response`, `under_review`, …) keeps `Purchased` (Q4). The verifier reads
the disputes only when `latest_charge.disputed` is `true`, so a normal payment costs one call.

### 5.5 Refunds and disputes

- One-time: `Parse` takes `payment_intent` from the charge or dispute payload into
  `PaymentIntentId`; `GetEventAsync` reads the purchase fresh (5.4). The state says `Refunded` when the refund is full or the dispute is lost.
- Subscription: a refund or a dispute does not change the Stripe subscription status.
  `GetEventAsync` finds the subscription of the payment (Checkout session of the payment, else the invoice payment
  lookup, then the invoice's subscription) and reads it fresh. Then, as for Google Play, it
  changes `Status` only when the fresh subscription has ended (`canceled` or
  `incomplete_expired` → `Expired`):
  - full refund of the payment → `Refunded`, `RevocationReason = Other`;
  - lost dispute → `Revoked`, `RevocationReason = Unknown`.

  A live subscription stays live: a refund of one renewal is not a cancel. To end access at
  once, the merchant cancels the subscription in Stripe ("cancel immediately"); the
  `customer.subscription.deleted` event then gives `Expired`. The guide says this.
- A payment that belongs to neither (no session, no invoice): the notification has
  `PaymentIntentId` and a purchase snapshot with empty line items.
- Since `basil`, `Charge.invoice` and `PaymentIntent.invoice` may be gone; the invoice payment
  lookup replaces them (its `payment` filter is verified; the rest is confirmed in PR-C). If the lookup is not available, the notification gets
  no subscription snapshot and logs event 4002, like a Google voided purchase without state.

### 5.6 `ObservedAt` and freshness

- The verifier and `GetEventAsync` read `TimeProvider.GetUtcNow()` just before the API call that
  returns the state, and set `ObservedAt` to that value (the PR-A rule of the entitlements plan:
  a lower bound of the time the store built the state). For a state built from more than one call
  (a session, then a subscription), the time before the first call of the state object is used:
  the time before the subscription or the PaymentIntent read.
- No snapshot is ever built from the event payload: the order is not guaranteed and the payload
  version is not the library pin.
- The webhook path makes no Stripe API call. `Parse` checks the signature and returns the IDs and
  the kind, so the endpoint writes the inbox row and answers 2xx at once (2.2). A Stripe 429 or
  timeout can therefore never turn into a webhook 5xx. There is no `ResolveState` option.
- The host worker calls `GetEventAsync(eventId)` (or the verifier with the resolved ID). It reads
  the event from the API (a retrieved event keeps its own `api_version`, verified in the plan
  review), resolves the subscription or the payment, and reads the fresh state. A transient error
  there is a worker retry, not a lost webhook.
- Deduplication in the library is not needed: the state is read fresh, so a replayed or a
  duplicate event (Stripe can send two events for one object) gives the same result. The host
  inbox still deduplicates on `NotificationId` to save work.

### 5.7 Account binding

The host puts its own user ID (or an account token) in the session when it creates it:
`client_reference_id`, and `subscription_data.metadata[account_token]` or
`payment_intent_data.metadata[account_token]` (key = `AccountTokenMetadataKey`).

One order on every path (`sub_…`, `pi_…`, `cs_…` proofs, `GetEventAsync`,
`ListSubscriptionsAsync`), so the same purchase always gives the same token:

1. `metadata[key]` of the subscription or the PaymentIntent. If it is set, it is the token.
2. Else `client_reference_id` of the Checkout session: the session the proof named, or one lookup
   by `subscription` / `payment_intent` (logs event 3002 at Debug). A Payment Link URL can set
   `client_reference_id` but not metadata, so Payment Links use this step.
3. Else `null`. A `null` token gives no grant (`AccountTokenMissing` in the entitlements package).

A conflict is only logged: when the proof is a `cs_…` (the session is already read) and its
`client_reference_id` differs from the metadata token, the metadata token is returned and Warning
event 3001 is logged (no values). No extra call is made only to look for a conflict.
The metadata is set server-side by the host when it creates the session, so it wins. A
`client_reference_id` from a Payment Link URL is client-controlled: a user can put another
user's ID in it and so pay for that user, which gives the payer nothing. The guide says to use
metadata, not Payment Link URL parameters, when the payer must be the account holder.

The value is usually not a UUID; the entitlements compare uses ordinal equality for two non-UUID
tokens (entitlements plan 5.1 step 3). The host guide sample compares as strings for Stripe.

### 5.8 Verifier flows

`VerifySubscriptionAsync`:

1. Check the prefix (3.3).
2. `cs_…`: read the session. `mode != subscription` → `MalformedData`. No `subscription` yet
   (`status = open`) → non-transient `StoreApiException` with `ErrorCode = "session_incomplete"`.
3. `observedAt = now`; read the subscription (expanded `latest_invoice`).
4. `livemode` against the key mode → `EnvironmentNotAccepted`.
5. Product check (3.3, Q2) → `ProductMismatch`.
6. Account token (5.7), map (5.3), set `ObservedAt`.

`VerifyPurchaseAsync`: the same for `pi_…` / `cs_…` with `mode = payment`, then disputes when
`latest_charge.disputed` (5.4). The session (for line items and `client_reference_id`) is read
for a `pi_…` token only when the PaymentIntent has no product metadata or no account token.

`ListSubscriptionsAsync` pages 100 at a time and yields snapshots; `ObservedAt` = the time before
each page request. Missing account tokens trigger the session lookup per item, so the guide tells
hosts to set the metadata.

### 5.9 Options validation (`ValidateOnStart`)

| Option | Rule |
|---|---|
| `SecretKey` | required; prefix `sk_live_`, `sk_test_`, `rk_live_` or `rk_test_`. `pk_…` → "a publishable key cannot read purchases"; `sk_org_…` → not supported. The message never contains the key |
| `WebhookSecrets` | at least one; each starts with `whsec_`; no blank entries |
| `WebhookTolerance` | > 0 and ≤ 1 hour |
| `ApiVersion` | matches `^\d{4}-\d{2}-\d{2}(\.[a-z]+)?$` |
| `AccountTokenMetadataKey` | 1–40 characters (Stripe metadata key limit, unverified, PR-B) |
| `ApiBaseUrl` | absolute HTTPS URI |

The mode (live or test) comes from the key; there is no `AcceptedEnvironments` option, because a
live key cannot read test objects. Restricted keys are recommended (read-only): Subscriptions,
Checkout Sessions, PaymentIntents, Charges, Disputes, Invoices, Events: Read. The exact resource
names in the Dashboard are confirmed in PR-B.

### 5.10 DI and lifetimes

```csharp
services.AddStoreBilling()
    .AddStripe(o =>
    {
        o.SecretKey = configuration["Stripe:RestrictedKey"];
        o.WebhookSecrets.Add(configuration["Stripe:WebhookSecret"]);
    });
```

- Like `AddGooglePlay`: options + validator, typed `StripeApiClient` with a 30-second timeout,
  `RedactLoggedHeaders(_ => true)`, `RemoveAllLoggers()` (the URI holds IDs), optional
  `Action<IHttpClientBuilder>`. `StripeWebhookVerifier` singleton; parser and verifier transient;
  `IStoreVerifier` enumerable and keyed `Store.Stripe`.
- Calling `AddStripe` twice keeps one registration (`TryAdd…`), as the other stores do.

### 5.11 Logging

| ID | Level | Event |
|---|---|---|
| 1001 | Information | Stripe webhook rejected: `{Failure}` |
| 2001 | Information | Stripe API `{Operation}` returned `{StatusCode}` in `{DurationMs}` ms (request `{RequestId}`) |
| 2002 | Warning | Stripe API `{Operation}` failed: `{Reason}` after `{DurationMs}` ms |
| 3001 | Warning | Stripe account token in metadata differs from `client_reference_id`; the metadata token is used |
| 3002 | Debug | Stripe account token read from the Checkout session |
| 4001 | Information | Stripe notification parsed: `{RawType}` (`{Kind}`) |
| 4002 | Warning | Stripe notification state could not be resolved (`{Reason}`); no snapshot |

Never logged: the secret key, webhook secrets, the `Stripe-Signature` header, bodies, metadata,
`client_reference_id`, customer IDs, emails, URIs. Exception messages follow the same rule.

## 6. Decision: own REST client (ADR-0008)

Options:

1. `Stripe.net` 53.x as a dependency.
2. An own small REST client with source-generated `System.Text.Json` models (the ADR-0005
   precedent), and webhook HMAC with the base library.

| Criterion | `Stripe.net` | Own client |
|---|---|---|
| AOT and trimming | depends on `Newtonsoft.Json` (reflection); no AOT statement; the package could not be marked AOT-compatible | source-generated; the package stays `IsAotCompatible` like the core and the App Store package |
| Dependency size and conflicts | a large package plus `Newtonsoft.Json`. Many hosts already use `Stripe.net` to create sessions. A new major ships about every half year and fixes are only on the latest major, so a library pin forces the host's major (diamond conflict) | none beyond `Microsoft.Extensions.*` (ADR-0003) |
| API versioning | each release pins the API version current at release; the host and the library must agree | the library sends its own `Stripe-Version` per request, independent of the host's `Stripe.net` and the account default |
| Public API | Stripe types would leak or need wrapping | own types only |
| HTTP stack | own `HttpClient` handling, own retries (2 by default) | `IHttpClientFactory`, host resilience handlers, no hidden retries |
| Work | none for models | about 10 records and 9 GET calls; webhook HMAC is ~40 lines with `HMACSHA256` and `FixedTimeEquals` |
| Risk | — | we follow Stripe changes for the fields we read (section 12) |

Recommendation: option 2. The surface is small and read-only, and it keeps the package free of a
fast-moving dependency that many hosts already pin themselves. ADR-0008 records it; ADR-0003 gets
"`StoreBilling.Stripe` adds no store dependency". (ADR-0007 is reserved for the entitlements EF
Core package; the number is checked against the index before the commit.)

## 7. Recovery and reconciliation

- **Missed webhooks.** Stripe retries for 3 days (live). After a longer outage, call
  `ListEventsAsync(since, types)` with the recommended types; put each `NotificationId` in the
  inbox; the unique key removes the ones the host already has. Events are kept 30 days.
- **Worker.** The inbox can keep only the event ID: the worker calls `GetEventAsync(eventId)` and
  gets the notification with a fresh snapshot. It needs no stored payload and no signature again,
  because the API call is authenticated.
- **Reconciliation job.** `ListSubscriptionsAsync` with `CreatedAfter` or per `CustomerId`, plus a
  refresh of grants near or past `ExpiresAt` through `VerifySubscriptionAsync(sub_…)`. A one-time
  purchase is refreshed with `VerifyPurchaseAsync(pi_…)`; lost refunds older than 30 days are
  found only that way.

## 8. Tests (`tests/StoreBilling.Stripe.Tests`)

Tests first, from the tables in sections 4 and 5.

- **Signatures without network.** Tests make a random `whsec_…` secret per test, build the body,
  compute `t` and `v1` with `HMACSHA256`, and pass the header. Cases: valid; body changed by one
  byte; wrong secret; second `v1` matches (rotation); second secret in `WebhookSecrets` matches;
  only `v0`; missing `t`; two `t`; non-hex `v1`; extra spaces and unknown keys; timestamp at
  exactly the tolerance (pass) and 1 s over (fail), in the past and in the future
  (`FakeTimeProvider`); tolerance checked after the signature (a bad signature with an old
  timestamp gives `InvalidSignature`); `livemode` mismatch; `account` field; body over 1 MiB;
  invalid JSON with a valid signature.
- **Fake HTTP.** A fake `HttpMessageHandler` returns JSON written by hand from the API reference
  shapes. Synthetic IDs have the real shapes, including the `_test_` / `_live_` parts and `_`
  after the prefix (`cs_test_a1B2c3D4e5`, `cs_live_a1B2c3D4e5`, `sub_1QaBcD2eFgH3iJ4k`,
  `pi_3QaBcD2eFgH3iJ4k`, `evt_1QaBcD2eFgH3iJ4k`, `in_1QaBcD…`, `ch_3QaBcD…`, `dp_1QaBcD…`);
  no real data. ID check tests: each real shape passes; an empty suffix, a space, `/`, `%`, `..`
  and an over-long ID fail. Assertions on every request: `Bearer`
  key, `Stripe-Version` = the option, no `Idempotency-Key`, the expand parameters, URL-encoded IDs.
- **Mapping.** One test per row of the status tables (5.3, 5.4); multi-item subscription with
  per-item `ExpiresAt`; `past_due` with and without `next_payment_attempt`; trial; cancel at
  period end; partial vs full refund; lost dispute; zero-decimal currency; unknown status →
  `Unknown`; pre-basil invoice field and basil `parent.subscription_details`.
- **Account binding.** metadata only; session only; both equal; both different (event
  3001, the metadata token is returned); neither; the session lookup is skipped when metadata
  exists (request count); the same purchase gives the same token through a `sub_`/`pi_` proof, a
  `cs_` proof and `GetEventAsync`.
- **Ordering.** `ObservedAt` is the clock time before the state call (the fake handler advances the
  `FakeTimeProvider` during the call, and the test asserts the earlier value).
- **Parser.** One test per row of section 4 for `Parse`; `Parse` never calls the fake handler
  (the handler throws if called); `GetEventAsync` resolves the state for each row; `GetEventAsync`; `ListEventsAsync` paging; refund on a live subscription keeps
  it live; refund on a canceled subscription → `Refunded`.
- **Errors.** 404 `resource_missing`, 401, 429, 500, timeout, `Stripe-Should-Retry`, caller
  cancellation.
- **Options.** Each validator rule; no key in any message.
- **Logging.** A capturing logger asserts that no key, secret, header value, body or metadata
  value appears in any log text or exception message.
- **Entitlements fit (no code change there).** One test in the Stripe test project applies a
  Stripe snapshot through the in-memory entitlements store: `StoreKey` = `pi_…` for a purchase,
  price → `PlanId` matching. It runs after entitlements PR-C is merged; until then it is skipped
  by not being added.
- **Optional, not in CI.** A manual sandbox check with the Stripe CLI (`stripe trigger`) and a
  test-mode restricted key confirms the unverified points of section 13.3. Its results go in the
  PR text, without keys or IDs.

Coverage at or above the current baseline; `dotnet format` and warnings as errors as usual.

## 9. AOT, public API, packaging

- `IsAotCompatible` stays on (from `Directory.Build.props`); no `Newtonsoft.Json`; JSON through a
  `StripeJsonContext`. A trimming warning fails the build.
- `PublicAPI.Shipped.txt` empty and `PublicAPI.Unshipped.txt` with the new package API; core
  `PublicAPI.Unshipped.txt` gets the three enum members.
- Package `StoreBilling.Stripe`, same metadata as the other packages, tags `stripe`,
  `subscriptions`, `billing`, `webhooks`. Released in the next minor version after it merges.

## 10. Host guide additions (PR-C)

New section "Web purchases with Stripe":

- Create the Checkout session in your own code (`Stripe.net` or HTTP) with `client_reference_id`
  and `subscription_data.metadata[account_token]` / `payment_intent_data.metadata[account_token]`.
  Put `{CHECKOUT_SESSION_ID}` in `success_url`; the web client sends that `cs_…` ID to your
  backend, which calls `VerifySubscriptionAsync` or `VerifyPurchaseAsync`. Do not grant from the
  redirect alone.
- Webhook endpoint sample (minimal API): read the raw body bytes before any JSON binding, call
  `parser.Parse(body, Request.Headers["Stripe-Signature"])` (no Stripe API call), store
  `NotificationId` in the inbox, answer 2xx after the commit. The recommended event list (section 4).
- Worker: `GetEventAsync(eventId)`; recovery with `ListEventsAsync`; reconciliation.
- Access rules for Stripe: `past_due` (grace while Stripe retries), a refund does not cancel the
  subscription (cancel it to end access), `pause_collection` keeps `Active`, compare
  `AccountToken` as a string when it is not a UUID.
- Keys: a restricted read-only key; two webhook secrets during a rotation; the library pins its
  `Stripe-Version`, so the account default version does not change what it reads.
- **Store rules on links to web payments** (the library enforces none of this; the host checks the
  current rules with its own counsel):
  - Apple App Review Guidelines 3.1.1: in-app purchase is required to unlock features,
    subscriptions or premium content in the app. 3.1.1(a) and 3.1.3: outside the United States
    storefront, an app may not have buttons, external links or other calls to action that send
    users to other purchase methods, except with a link entitlement where Apple offers one; the
    United States storefront allows such links.
    (<https://developer.apple.com/app-store/review/guidelines/>)
  - Google Play Payments policy: in-app digital goods and subscriptions must use Google Play
    billing (section 2); apps may not lead users to other payment methods through webviews, buttons
    or links (section 4), except in eligible countries for apps enrolled in the alternative billing
    or external offers programs (sections 8 and 9).
    (<https://support.google.com/googleplay/android-developer/answer/9858738>)
  - Access bought on the web can be honored in the mobile apps through the shared entitlements;
    whether the app may say so, or link to the web, depends on the rules above (Q5).

## 11. Docs and ADR changes (in the PRs named)

| Document | Change | PR |
|---|---|---|
| ADR-0008 (new) | Stripe through an own REST client (section 6) | A |
| ADR-0003 | `StoreBilling.Stripe` may use only the `Microsoft.Extensions.*` packages | A |
| `docs/adr/README.md` | index row | A |
| `docs/architecture.md` | intro and goals (web payments in scope for Stripe), package diagram, layer table column, Stripe columns in the snapshot tables, `NotificationKind` note, environments (key mode), security (webhook HMAC, tolerance) | B, C |
| `AGENTS.md`, `README.md` | layout line; project sentence "App Store, Google Play and Stripe"; README sample | C |
| `docs/guides/host-integration.md` | section 10 | C |
| `CHANGELOG.md` | each PR | A, B, C |
| `docs/plans/entitlements.md` section 7 | The "Refund, dispute lost" row: a one-time purchase → `Refunded`, access ends at once; a refund or a lost dispute of one subscription invoice keeps a live subscription live, and only an ended subscription becomes `Refunded` / `Revoked` (5.5) | this plan PR (done) |
| `docs/architecture.md` | the same rule in the Stripe notes of the snapshot section | C |

## 12. Risks

| Risk | Mitigation |
|---|---|
| Stripe changes a field we read in a new major API version | The library pins `Stripe-Version`; a pin change is a minor release after a check of the changelog; models are tolerant (unknown fields ignored, missing ones → `null` → `Unknown`) |
| Webhook payloads use the account version, not the pin | The parser reads only IDs and stable keys, and reads both invoice subscription paths |
| `past_due` with long Stripe retry schedules keeps access for weeks | It follows the merchant's own retry settings (Q1); `send_invoice` subscriptions go to `OnHold` |
| A refund of a renewal does not end access | Documented; the merchant cancels the subscription to end access (5.5) |
| `basil` moved invoice links; the invoice payment response path is not checked yet | Confirmed in PR-C against the API reference; without it the notification has no subscription snapshot and logs 4002 |
| Thin events are Stripe's recommendation for new integrations | Q3; the signature scheme and the IDs-only parser fit a later additive `ParseThinAsync` |
| A key or a secret leaks into logs | Header redaction, no default HTTP loggers, a logging test (section 8) |
| A forged `client_reference_id` | Metadata (set server-side) always wins; a conflict is logged (5.7). A forged value without metadata only makes the payer pay for another account |
| Clock skew on the host | 5-minute default tolerance; the guide asks for NTP |
| Rate limits during reconciliation | Pages of 100; the host adds back-off; 429 is transient |

## 13. Decisions and unverified points

### 13.1 Maintainer decisions (Q1–Q6, closed in the round 1 review)

- **Q1. `past_due`.** `GracePeriod` until `latest_invoice.next_payment_attempt` while Stripe has a
  retry planned; `OnHold` when no retry is planned. A subscription with
  `collection_method = send_invoice` has no `next_payment_attempt` (the customer pays the invoice
  by hand), so its `past_due` state is always `OnHold`. The XML docs and the host guide say this.
- **Q2. `PurchaseProof.ProductId`.** An empty value means "no check"; a non-empty value must match
  a product or a price of a line item (3.3).
- **Q3. Thin events.** Snapshot events (classic webhook endpoints) in the first release. Thin
  events come later as an additive method, after a check that the v1 billing events exist as thin
  events.
- **Q4. Open disputes on one-time purchases.** `Purchased` until the dispute is `lost`; the kind
  `RefundReviewRequested` lets a host act earlier (5.4).
- **Q5. Store rules in the guide.** Facts with links only, as in section 10, and a sentence that the
  host checks the rules with its own counsel.
- **Q6. Bare PaymentIntent line items.** Fixed metadata keys `product_id` and `price_id` (5.4).

### 13.2 Facts verified in the plan review

- `2026-11-18.endive` is the current API version (2.3).
- `GET /v1/checkout/sessions` filters on `subscription` and `payment_intent` (5.2, 5.7).
- `GET /v1/invoice_payments` has a `payment` filter (5.2, 5.5).
- A retrieved event (`GET /v1/events/{id}`) keeps its own `api_version` (5.6).
- The HMAC order (`{t}.{body}`, every `v1`, constant-time compare) and the tolerance rule match the
  Stripe docs (5.1).
- Real Checkout Session IDs have `_` after the prefix (`cs_test_…`, `cs_live_…`) (5.2).

### 13.3 Unverified points to confirm in the PRs

- PR-B: `expand[]=data.line_items` on the session list; `Invoice.next_payment_attempt` and
  `collection_method`; Charge `amount_refunded`, `refunded`, `disputed`; the
  `Stripe-Should-Retry` header; Stripe's zero-decimal currency list; the metadata key length
  limit; the restricted key resource names. Results in 13.4.

### 13.4 PR-B results (checked 2026-12-04)

| Point | Result | Source |
|---|---|---|
| `expand[]=data.line_items` on `GET /v1/checkout/sessions` | Confirmed by rule: `line_items` is "includable" (returned only with `expand`), and list expansions use the `data.` prefix. The list page itself does not name it | <https://docs.stripe.com/api/checkout/sessions/object>, <https://docs.stripe.com/expand> |
| `Invoice.next_payment_attempt`, `collection_method` | Confirmed: nullable timestamp, "`null` for invoices where `collection_method=send_invoice`"; `collection_method` is `charge_automatically` or `send_invoice` on the invoice and on the subscription | <https://docs.stripe.com/api/invoices/object>, <https://docs.stripe.com/api/subscriptions/object> |
| Charge `amount`, `amount_refunded`, `refunded`, `disputed`, `payment_intent`, `created` | Confirmed. `refunded` is `true` only for a full refund | <https://docs.stripe.com/api/charges/object> |
| `Stripe-Should-Retry` | Confirmed: `true` (retry with back-off), `false` (do not retry), absent (decide from the status) | <https://docs.stripe.com/error-low-level> |
| Zero-decimal currencies | Confirmed: BIF, CLP, DJF, GNF, JPY, KMF, KRW, MGA, PYG, RWF, UGX, VND, VUV, XAF, XOF, XPF. Special cases: ISK and UGX are sent as two-decimal values (`500` = 5), so the mapper divides them by 100; HUF and TWD are zero-decimal for payouts only. The page names three-decimal support but lists no currencies; the mapper uses the ISO 4217 three-decimal codes BHD, JOD, KWD, OMR, TND (not confirmed) | <https://docs.stripe.com/currencies> |
| Metadata key length | Confirmed: 40 characters (50 keys, values up to 500 characters, no `[` or `]` in keys) | <https://docs.stripe.com/api/metadata> |
| Restricted key resource names | Not confirmed: the page shows only examples ("Payment Intents", "Customers", "Disputes") and the levels None, Read, Write (GET needs Read). The guide (PR-C) names the resources the library reads, and the manual sandbox check confirms the Dashboard names | <https://docs.stripe.com/keys/restricted-api-keys> |
| Also read | Subscription item `current_period_end` is on the item; `price.product` is a string ID unless expanded; `discounts` is an array of IDs (expandable); the error object has `type` and `code`. The `Request-Id` response header is not on the error pages; the client logs it when present | <https://docs.stripe.com/api/subscription_items/object>, <https://docs.stripe.com/api/errors> |
- PR-C: the response path from an invoice payment to its invoice, and the invoice
  `parent.subscription_details.subscription` path; whether `Charge.invoice` is gone in the pinned
  version; `billing_reason` values on `invoice.paid`.
- Apple 3.1.1(a) and 3.1.3 wording: the text above comes from a summary of the guidelines page,
  not a full quote; PR-C reads the page again before the guide text is merged.

### 13.5 PR-C results (checked 2026-12-04)

| Point | Result | Source |
|---|---|---|
| Invoice payment lookup | Confirmed: `GET /v1/invoice_payments` with `payment[type]=payment_intent` and `payment[payment_intent]`; `limit` 1–100. The object has `invoice` (string, expandable), `payment.type`, `payment.payment_intent`, `status` (`open`, `paid`, `canceled`), `is_default`. `expand[]=data.invoice` follows the general expand rule (the list page shows no example); the tests use that shape | <https://docs.stripe.com/api/invoice-payment/list>, <https://docs.stripe.com/api/invoice-payment/object> |
| Invoice subscription path | Confirmed: `parent.subscription_details.subscription`; `parent.type` is `subscription_details` or `quote_details` | <https://docs.stripe.com/api/invoices/object> |
| `Charge.invoice` | Confirmed removed in `2025-03-31.basil` ("Removed the `invoice` field from the PaymentIntent and Charge objects"); its example uses the `payment[type]` filter above | <https://docs.stripe.com/changelog/basil/2025-03-31/add-support-for-multiple-partial-payments-on-invoices> |
| `billing_reason` values | `automatic_pending_invoice_item_invoice`, `manual`, `quote_accept`, `subscription` (no longer in use), `subscription_create`, `subscription_cycle`, `subscription_threshold`, `subscription_update`, `upcoming`. Only `subscription_create` gives `SubscriptionPurchased` | <https://docs.stripe.com/api/invoices/object> |
| Events list | "going back up to 30 days"; `types` up to 20 exact names (not with `type`; only `type` takes a `*` wildcard, so the library rejects `*` in `types`); `limit` 1–100; `starting_after`. The `created[gte]` form is the general range-filter shape (the events page shows `created` only as an object or an integer) | <https://docs.stripe.com/api/events/list> |
| Restricted key permissions | The permissions reference maps endpoints to permissions: `subscription_read`, `checkout_session_read`, `dispute_read`, `invoice_read` (also `/v1/invoice_payments`), `event_read`, `charge_read`. `GET /v1/payment_intents/{id}` is not in the table; the guide says to check it in the Dashboard. Dashboard display names are confirmed only for the examples "Payment Intents" and "Disputes" | <https://docs.stripe.com/keys/permissions-reference>, <https://docs.stripe.com/keys/restricted-api-keys> |
| Apple 3.1.1, 3.1.1(a), 3.1.3, 3.1.3(b) | Read again: 3.1.1(a) and 3.1.3 make an exception for the United States storefront (no entitlement needed for buttons and links there); other storefronts allow links only with an entitlement where Apple offers one. 3.1.3(b) Multiplatform Services: web-bought access may be used in the app only if the items are also available as in-app purchases; no United States exception. The guide text follows the page | <https://developer.apple.com/app-store/review/guidelines/> |
| Google Play Payments | Sections 2, 4, 8 and 9 as in section 10; a separate US page says Google Play Billing is not required in the US as of 29 October 2025; alternative billing fees from 1 October 2026; the 21 October 2026 update gives external content links until 1 February 2027 | <https://support.google.com/googleplay/android-developer/answer/9858738>, <https://support.google.com/googleplay/android-developer/answer/15582165> |

## 14. PR split

Each PR is reviewed before the next one starts; all go into `main`.

### PR-A: core additions, webhook verification, ADR-0008

- Core: `Store.Stripe`, `NotificationKind.SubscriptionUpdated`,
  `VerificationFailure.TimestampOutOfTolerance`, `PurchaseProof` docs.
- New package skeleton, `StripeOptions` (+ validator), `StripeEvent` envelope model,
  `StripeJsonContext`, `StripeWebhookVerifier`, log event 1001.
- Tests: section 8 "Signatures", options.
- ADR-0008, ADR-0003 amendment, index, CHANGELOG.

### PR-B: API client, mapper, verifier, DI

- `StripeApiClient`, raw models, `StripeMapper`, `StripeVerifier` (subscription, purchase, account
  binding, `ListSubscriptionsAsync`), `AddStripe`, log events 2001–3002.
- Tests: fake HTTP, mapping, binding, ordering, errors, logging.
- Architecture: diagram, layer table, snapshot tables. CHANGELOG.

### PR-C: notification parser, refunds and disputes, recovery, docs

- `StripeNotificationParser` (`Parse`, `GetEventAsync`, `ListEventsAsync`),
  `StripeNotification`, kind mapping (section 4), refund and dispute overlay (5.5), log events
  4001–4002.
- Tests: parser and the entitlements fit test (after entitlements PR-C is merged).
- Host guide section 10, README, AGENTS.md, architecture rest, CHANGELOG.
