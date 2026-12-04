# Plan: Google Play package and release 0.1.0

Status: DONE. PR-A, PR-B and PR-C (release 0.1.0 preparation) implemented; the results of their
checks are in section 12.2. The tag `v0.1.0` is a maintainer action (section 9)
Issues: #3 (Google Play), #4 (the parts that are not done yet: Google Play DI, README sample for
both stores, release 0.1.0)
Source of truth: [architecture](../architecture.md), [ADRs](../adr/README.md),
[App Store plan](app-store.md). This plan follows the decisions of the App Store plan where they
apply to both stores (Q1–Q5 there). When this plan must change the architecture text or an ADR, it
says so in section 10 and asks first.

Note on issue #3: its first text says "built on the official `Google.Apis.AndroidPublisher.v3`
client" and names a `PlayPurchasesClient`. ADR-0005 and the architecture replace this: an own
REST client named `PlayDeveloperApiClient`. This plan follows ADR-0005.

## 1. Scope

In scope:

- `StoreBilling.GooglePlay`: raw models, `PushTokenVerifier`, `PlayDeveloperApiClient`,
  `GooglePlayMapper`, `GooglePlayVerifier`, `GooglePlayNotificationParser`, DI (`AddGooglePlay`).
- Additive core changes: new `NotificationKind` members for Google events (section 4.1).
- README: end-to-end sample for both stores.
- Release 0.1.0 (section 9).

Out of scope: `StoreBilling.AspNetCore`, `subscriptionsv2.revoke` /
`cancel` / `defer`, `products.consume`, the refund review API, consumables, Pub/Sub "unwrapped"
push, application default credentials and workload identity (Q3), more than one package name per
registration. (`voidedpurchases.list` moved into PR-B with issue #15.)

## 2. Google protocol facts

Checked on 2026-12-03. Sources: the Android Publisher discovery document
(`https://androidpublisher.googleapis.com/$discovery/rest?version=v3`, revision `20261203`), the
RTDN reference (`developer.android.com/google/play/billing/rtdn-reference`, last updated
2026-11-20), the subscription lifecycle page (`.../billing/lifecycle/subscriptions`, 2026-11-20),
the Pub/Sub push pages (`cloud.google.com/pubsub/docs/push` and
`.../authenticate-push-subscriptions`, 2026-12-02), and the `Google.Apis.Auth` 1.78.0 package
(nuspec, XML docs, reflection). "Unverified" means general knowledge; the implementer confirms it
in the PR that uses it.

### 2.1 Developer API

| Fact | Value | Source |
|---|---|---|
| Root URL | `https://androidpublisher.googleapis.com/` | discovery (verified) |
| OAuth scope | `https://www.googleapis.com/auth/androidpublisher` (the only scope) | discovery (verified) |
| Get subscription | `GET androidpublisher/v3/applications/{packageName}/purchases/subscriptionsv2/tokens/{token}` → `SubscriptionPurchaseV2` | discovery (verified) |
| Get one-time purchase | `GET androidpublisher/v3/applications/{packageName}/purchases/productsv2/tokens/{token}` → `ProductPurchaseV2` (`getproductpurchasev2`) | discovery (verified) |
| Acknowledge subscription | `POST androidpublisher/v3/applications/{packageName}/purchases/subscriptions/{subscriptionId}/tokens/{token}:acknowledge`, body `SubscriptionPurchasesAcknowledgeRequest` (optional `developerPayload`, `externalAccountIds`); no response body. `subscriptionId` is the product ID. Not deprecated | discovery (verified) |
| Acknowledge one-time purchase | `POST androidpublisher/v3/applications/{packageName}/purchases/products/{productId}/tokens/{token}:acknowledge`, body `ProductPurchasesAcknowledgeRequest` (optional `developerPayload`); no response body. Not deprecated | discovery (verified) |
| `subscriptionsv2` has no acknowledge method; `productsv2` has no acknowledge method | — | discovery (verified; confirms ADR-0005) |
| `SubscriptionPurchaseV2` fields | `kind`, `regionCode`, `lineItems[]`, `startTime`, `subscriptionState`, `latestOrderId` (**not in the schema any more**; the lifecycle page examples still show it), `linkedPurchaseToken`, `pausedStateContext.autoResumeTime`, `canceledStateContext`, `inGracePeriodStateContext`, `onHoldStateContext`, `testPurchase` (empty object), `acknowledgementState`, `externalAccountIdentifiers`, `subscribeWithGoogleInfo`, `outOfAppPurchaseContext`, `etag` | discovery (verified) |
| `subscriptionState` | `SUBSCRIPTION_STATE_UNSPECIFIED`, `_PENDING`, `_ACTIVE`, `_PAUSED`, `_IN_GRACE_PERIOD`, `_ON_HOLD`, `_CANCELED` (canceled, not expired yet), `_EXPIRED`, `_PENDING_PURCHASE_CANCELED` | discovery (verified) |
| Line item | `productId`, `expiryTime`, `latestSuccessfulOrderId`, `autoRenewingPlan` (`autoRenewEnabled`, `recurringPrice` `Money`, `priceChangeDetails`, `planTransitionDetails`, `installmentDetails`, `priceStepUpConsentDetails`), `prepaidPlan`, `offerDetails` (`basePlanId`, `offerId`, `offerTags`), `offerPhase` (exactly one of `basePrice`, `freeTrial`, `introductoryPrice`, `prorationPeriod`), `signupPromotion` (`oneTimeCode` or `vanityCode`), `deferredItemReplacement`, `deferredItemRemoval`, `itemReplacement`, `developerTargetedOffers` | discovery (verified) |
| `Money` | `currencyCode`, `units` (int64 as string), `nanos` (int32) | discovery (verified) |
| `canceledStateContext` | one of `userInitiatedCancellation` (`cancelTime`, `cancelSurveyResult`), `systemInitiatedCancellation`, `developerInitiatedCancellation`, `replacementCancellation`; present only for `CANCELED` and `EXPIRED` | discovery (verified) |
| `externalAccountIdentifiers` | `obfuscatedExternalAccountId`, `obfuscatedExternalProfileId`, `externalAccountId` | discovery (verified) |
| `acknowledgementState` | `ACKNOWLEDGEMENT_STATE_UNSPECIFIED`, `_PENDING`, `_ACKNOWLEDGED` | discovery (verified) |
| `ProductPurchaseV2` fields | `productLineItem[]` (`productId`, `productOfferDetails`: `purchaseOptionId`, `offerId`, `offerTags`, `offerToken`, `quantity`, `refundableQuantity`, `consumptionState`, `preorderOfferDetails`, `rentOfferDetails`), `purchaseStateContext.purchaseState` (`PURCHASE_STATE_UNSPECIFIED`, `PURCHASED`, `CANCELLED`, `PENDING`), `acknowledgementState`, `orderId` (may be absent), `purchaseCompletionTime` (absent until payment completes), `testPurchaseContext.fopType`, `obfuscatedExternalAccountId`, `obfuscatedExternalProfileId`, `regionCode` | discovery (verified; matches ADR-0005) |
| `refundableQuantity` | quantity not refunded yet; reflects partial and full refunds | discovery (verified) |
| Grace period | `subscriptionState = IN_GRACE_PERIOD`, `autoRenewEnabled = true`; Google "dynamically extends the `expiryTime`" until the grace period ends. There is no separate grace end field | lifecycle page (verified) |
| Revoked subscription | after `subscriptionsv2.revoke` or a chargeback, RTDN `SUBSCRIPTION_REVOKED` is sent and the resource has `SUBSCRIPTION_STATE_EXPIRED` | lifecycle page (verified) |
| Canceled during account hold | `SUBSCRIPTION_STATE_CANCELED` with `expiryTime` in the past | lifecycle page (verified) |
| Acknowledgement window | not acknowledged within three days → refund and revoke | lifecycle page (verified) |
| Time format | RFC 3339 UTC `Z`, 0, 3, 6 or 9 fractional digits (`google-datetime`) | discovery `format` (verified); 9 digits are more than `DateTimeOffset.Parse` reads, so the parser truncates to 7 |
| Error body | `{ "error": { "code", "message", "status", "errors": [ { "domain", "reason", "message" } ] } }` | unverified (general Google API error model, AIP-193; not on the Android Publisher pages) |
| Error codes | 400 invalid token or value, 401 token problem, 403 no permission (service account not linked in Play Console), 404, 410 token no longer valid (purchase too old), 429 quota, 5xx | unverified (general knowledge). The mapping in 5.2 does not depend on `reason` strings |
| `subscriptionsv2.get` with a one-time token (and the other way round) | 4xx | unverified; AcknowledgeAsync (5.3) depends on it, a test with the real API is not possible here, so the probe treats every non-transient 4xx as "not this kind" |

### 2.2 Real-time developer notifications (RTDN)

| Fact | Value | Source |
|---|---|---|
| Push body (wrapped) | `{ "message": { "attributes", "data" (base64), "messageId", "message_id", "publishTime", "publish_time" }, "subscription", "deliveryAttempt"? }` | Pub/Sub push page (verified). "Unwrapped" push sends the raw data as the body; not supported (out of scope) |
| `DeveloperNotification` | `version`, `packageName`, `eventTimeMillis`, and exactly one of `subscriptionNotification`, `oneTimeProductNotification`, `voidedPurchaseNotification`, `pendingRefundReviewNotification`, `testNotification` | RTDN reference (verified) |
| `eventTimeMillis` | the table says `long`; every example sends a string (`"1503349566168"`) → read both | RTDN reference (verified) |
| `subscriptionNotification` | `version`, `notificationType`, `purchaseToken`. No `subscriptionId` any more | RTDN reference (verified) |
| Subscription codes | 1 RECOVERED, 2 RENEWED, 3 CANCELED, 4 PURCHASED, 5 ON_HOLD, 6 IN_GRACE_PERIOD, 7 RESTARTED, 8 PRICE_CHANGE_CONFIRMED (deprecated), 9 DEFERRED, 10 PAUSED, 11 PAUSE_SCHEDULE_CHANGED, 12 REVOKED, 13 EXPIRED, 17 ITEMS_CHANGED, 18 CANCELLATION_SCHEDULED, 19 PRICE_CHANGE_UPDATED, 20 PENDING_PURCHASE_CANCELED, 21 PLAN_TRANSITION_UPDATED, 22 PRICE_STEP_UP_CONSENT_UPDATED. 14–16 are not documented | RTDN reference (verified; the architecture lists only 1–13, 19, 20) |
| `oneTimeProductNotification` | `version`, `notificationType` (1 PURCHASED, 2 CANCELED), `purchaseToken`, `sku` | RTDN reference (verified) |
| `voidedPurchaseNotification` | `purchaseToken`, `orderId`, `productType` (1 subscription, 2 one-time), `refundType` (1 full, 2 quantity-based partial) | RTDN reference (verified) |
| `pendingRefundReviewNotification` | `version`, `pendingRefundToken`, `orderId`, `refundReason` (7 = chargeback), `obfuscatedAccountId`, `obfuscatedProfileId`; no purchase token | RTDN reference (verified; new, not in the architecture) |
| `testNotification` | `version` | RTDN reference (verified) |
| `messageId` | unique ID; Google recommends to deduplicate on it | RTDN reference (verified) |

### 2.3 Pub/Sub push authentication

| Fact | Value | Source |
|---|---|---|
| Header | `Authorization: Bearer <JWT>` | push auth page (verified) |
| Token | Google-signed OIDC JWT, `alg = RS256`; claims `aud`, `azp`, `email`, `email_verified`, `sub`, `iat`, `exp`, `iss = https://accounts.google.com` | push auth page (verified) |
| `aud` | the audience set on the push subscription (optional there; the push endpoint URL when not set) | push auth page (verified: "Optional: Enter an audience"); default value unverified |
| Checks Google asks for | signature, `aud`, `email` = the push service account, `email_verified = true` | push auth page (verified) |
| Token age | "may be up to an hour old" | push auth page (verified) |
| `iss` value `accounts.google.com` (no scheme) | Google ID tokens can have it; Google's own validator accepts both | unverified for Pub/Sub; accepting both is safe (both are Google) |
| RS256 keys | `https://www.googleapis.com/oauth2/v3/certs` (JWKS), the default of `SignedTokenVerificationOptions.CertificatesUrl` | `Google.Apis.Auth` XML docs (verified) |

### 2.4 `Google.Apis.Auth` 1.78.0 (latest on 2026-12-03)

| Fact | Value |
|---|---|
| Dependencies | `Google.Apis` and `Google.Apis.Core` 1.78.0, `System.Management` 7.0.2 (`net6.0` and `netstandard2.0` groups); `Google.Apis.Core` → `Newtonsoft.Json` 13.0.4. NuGetAudit: no known vulnerability today |
| AOT | `Newtonsoft.Json` uses reflection → the Google Play package stays not AOT-compatible (ADR-0005 consequence confirmed) |
| `JsonWebSignature.VerifySignedTokenAsync(string, SignedTokenVerificationOptions, CancellationToken)` | public |
| `SignedTokenVerificationOptions` public members | `TrustedAudiences`, `TrustedIssuers`, `CertificatesUrl`, `HttpClientFactory` (`Google.Apis.Http.IHttpClientFactory`), `IssuedAtClockTolerance`, `ExpiryClockTolerance` |
| Not public | `Clock` and `CertificateCache` are internal. The token time check uses the system clock, not `TimeProvider` (section 7.3) |
| Credentials | `GoogleCredential.FromJson` / `FromStream` / `FromFile` are `[Obsolete]` ("potential security risk"). Use `CredentialFactory.FromJson<ServiceAccountCredential>(json)`: it accepts only the `service_account` type |
| Access token | `ServiceAccountCredential.GetAccessTokenForRequestAsync`: caches the token and refreshes it before it expires |
| HTTP hook | `Google.Apis.Http.HttpClientFactory` has `protected virtual HttpMessageHandler CreateHandler(CreateHttpClientArgs)`; `ServiceAccountCredential.Initializer.HttpClientFactory` and `SignedTokenVerificationOptions.HttpClientFactory` take it |

## 3. Public API

Namespaces: `StoreBilling` (core), `StoreBilling.GooglePlay`. Every public member gets XML docs. No
Google type appears in the public API (ADR-0005). Records that hold a purchase token hide it in
`ToString()` (`PrintMembers` override), as in the App Store package.

### 3.1 Core additions (additive)

```csharp
public enum NotificationKind
{
    // ...existing members...
    SubscriptionOnHold,                    // Google 5
    SubscriptionPaused,                    // Google 10
    SubscriptionPauseScheduleChanged,      // Google 11
    SubscriptionPendingPurchaseCanceled,   // Google 20
    PurchaseCanceled,                      // Google one-time 2
    RefundReviewRequested,                 // Google pendingRefundReviewNotification
}
```

New members go at the end, so the existing numeric values do not change. No other core change.
`VerificationFailure` keeps its members (mapping in 5.1). `RevocationReason` keeps its members
(mapping in 5.4).

### 3.2 Google Play (`src/StoreBilling.GooglePlay/`)

```csharp
public sealed class GooglePlayOptions
{
    public string PackageName { get; set; } = "";                     // required
    public string ServiceAccountJson { get; set; } = "";              // optional; required for any API call
                                                                      // and when ResolveState is true
    public StoreEnvironments AcceptedEnvironments { get; set; }
        = StoreEnvironments.Production | StoreEnvironments.Sandbox;   // Sandbox = test purchase
    public string PushAudience { get; set; } = "";                    // both or none; required for ParsePushAsync
    public string PushServiceAccountEmail { get; set; } = "";
    public bool ResolveState { get; set; } = true;
    public Uri ApiBaseUrl { get; set; } = new("https://androidpublisher.googleapis.com/");
    internal Uri? PushCertificatesUrl { get; set; }                   // null = Google default; tests set it
}

// Layer 1: raw models. Own records, all properties nullable, store enums stay strings / ints, so a
// new Google value never fails deserialization. Source-generated System.Text.Json (internal
// GooglePlayJsonContext, camelCase, AllowReadingFromString for numbers).
public sealed record SubscriptionPurchaseV2 { /* fields in 2.1 except subscribeWithGoogleInfo (personal data, not modeled) */ }
public sealed record SubscriptionPurchaseLineItem { ... }
public sealed record AutoRenewingPlan { ... }   public sealed record PrepaidPlan { ... }
public sealed record OfferDetails { ... }        public sealed record OfferPhase { ... }
public sealed record SignupPromotion { ... }     public sealed record Money { ... }
public sealed record PlanTransitionDetails { ... }
public sealed record DeferredItemReplacement { ... }
public sealed record CanceledStateContext { ... } // + UserInitiatedCancellation, CancelSurveyResult
public sealed record PausedStateContext { ... }
public sealed record ExternalAccountIdentifiers { ... }
public sealed record ProductPurchaseV2 { ... }   public sealed record ProductLineItem { ... }
public sealed record ProductOfferDetails { ... } public sealed record PurchaseStateContext { ... }
public sealed record DeveloperNotification { ... }   // eventTimeMillis as long (string or number)
public sealed record SubscriptionNotification { ... }
public sealed record OneTimeProductNotification { ... }
public sealed record VoidedPurchaseNotification { ... }
public sealed record PendingRefundReviewNotification { ... }
public sealed record TestNotification { ... }
// Empty marker objects (testPurchase, freeTrial, basePrice, systemInitiatedCancellation, ...) are
// `JsonElement?`, so presence is visible and new fields inside them never break.
// internal: PubSubPushEnvelope, PubSubMessage, GoogleErrorResponse, PushTokenClaims.

// Layer 2: verification
public sealed class PushTokenVerifier
{
    public PushTokenVerifier(IOptions<GooglePlayOptions> options,
        IHttpMessageHandlerFactory handlerFactory, ILogger<PushTokenVerifier> logger); // PR-A: handlerFactory added (5.5)
    // Verifies the Authorization header value ("Bearer <JWT>"). Throws
    // SignatureVerificationException, or StoreApiException (transient) when Google keys cannot be read.
    public Task VerifyAsync(string? authorizationHeader, CancellationToken ct = default);
}

// Layer 3: Google Play Developer API (typed HttpClient)
public sealed class PlayDeveloperApiClient
{
    public PlayDeveloperApiClient(HttpClient httpClient, IOptions<GooglePlayOptions> options,
        TimeProvider timeProvider, ILogger<PlayDeveloperApiClient> logger);
    public Task<SubscriptionPurchaseV2> GetSubscriptionAsync(string purchaseToken, CancellationToken ct = default);
    public Task<ProductPurchaseV2> GetProductPurchaseAsync(string purchaseToken, CancellationToken ct = default);
    public Task AcknowledgeSubscriptionAsync(string productId, string purchaseToken, CancellationToken ct = default);
    public Task AcknowledgeProductPurchaseAsync(string productId, string purchaseToken, CancellationToken ct = default);
}

// Layer 4: mapping (pure functions, no I/O)
public static class GooglePlayMapper
{
    public static SubscriptionSnapshot ToSubscriptionSnapshot(string purchaseToken, SubscriptionPurchaseV2 subscription);
    public static PurchaseSnapshot ToPurchaseSnapshot(string purchaseToken, ProductPurchaseV2 purchase);
    public static SubscriptionStatus ToSubscriptionStatus(string? subscriptionState);
    public static NotificationKind ToNotificationKind(DeveloperNotification notification);
}

// Layer 5: facades
public sealed class GooglePlayVerifier : IStoreVerifier
{
    public GooglePlayVerifier(PlayDeveloperApiClient client, IOptions<GooglePlayOptions> options,
        ILogger<GooglePlayVerifier> logger);
    public Store Store => Store.GooglePlay;
    // VerifySubscriptionAsync, VerifyPurchaseAsync, AcknowledgeAsync (5.3), plus:
    public Task AcknowledgeSubscriptionAsync(string purchaseToken, CancellationToken ct = default);
    public Task AcknowledgePurchaseAsync(string productId, string purchaseToken, CancellationToken ct = default);
}

public interface IGooglePlayNotificationParser
{
    Task<GooglePlayNotification> ParsePushAsync(ReadOnlyMemory<byte> body, string? authorizationHeader,
        CancellationToken ct = default);
    // data = the decoded message data (the JSON bytes), as a Pub/Sub pull client gives it.
    Task<GooglePlayNotification> ParseMessageAsync(string messageId, ReadOnlyMemory<byte> data,
        DateTimeOffset publishTime, CancellationToken ct = default);
}
public sealed class GooglePlayNotificationParser : IGooglePlayNotificationParser
{ /* ctor(PushTokenVerifier, PlayDeveloperApiClient, IOptions<GooglePlayOptions>, ILogger) */ }

public sealed record GooglePlayNotification : StoreNotification
{
    public required string PackageName { get; init; }
    public string? PurchaseToken { get; init; }            // hidden in ToString
    public string? ProductId { get; init; }                // one-time: sku; subscription: from the resolved snapshot
    public required DeveloperNotification Payload { get; init; }
    public DateTimeOffset? PublishTime { get; init; }
    public SubscriptionSnapshot? Subscription { get; init; }
    public PurchaseSnapshot? Purchase { get; init; }
}

// DI
public static class GooglePlayStoreBillingBuilderExtensions
{
    public static StoreBillingBuilder AddGooglePlay(this StoreBillingBuilder builder,
        Action<GooglePlayOptions> configure, Action<IHttpClientBuilder>? configureHttpClient = null);
}
```

Internal types: `GoogleAccessTokenProvider` (holds the `ServiceAccountCredential`; singleton),
`IAccessTokenProvider` (seam for client tests), `GoogleHttpClientFactoryAdapter` (5.5),
`GoogleTime` (RFC 3339 with 9 digits), `GoogleMoney`, `GooglePlayLog` (`LoggerMessage`),
`GooglePlayOptionsValidator`.

## 4. NotificationKind mapping

### 4.1 Google → kind

`RawType` = the block name (`subscriptionNotification`, `oneTimeProductNotification`,
`voidedPurchaseNotification`, `pendingRefundReviewNotification`, `testNotification`; no known
block → `unknown`). `RawSubtype` = `notificationType` as an invariant string (voided:
`refundType`; others: `null`).

| Google | Kind |
|---|---|
| subscription 1 RECOVERED | `SubscriptionRecovered` |
| subscription 2 RENEWED | `SubscriptionRenewed` |
| subscription 3 CANCELED | `SubscriptionRenewalDisabled` |
| subscription 4 PURCHASED | `SubscriptionPurchased` |
| subscription 5 ON_HOLD | `SubscriptionOnHold` (new) |
| subscription 6 IN_GRACE_PERIOD | `SubscriptionInGracePeriod` |
| subscription 7 RESTARTED | `SubscriptionRenewalEnabled` |
| subscription 8 PRICE_CHANGE_CONFIRMED (deprecated), 19 PRICE_CHANGE_UPDATED, 22 PRICE_STEP_UP_CONSENT_UPDATED | `SubscriptionPriceChange` |
| subscription 9 DEFERRED | `SubscriptionRenewalExtended` |
| subscription 10 PAUSED | `SubscriptionPaused` (new) |
| subscription 11 PAUSE_SCHEDULE_CHANGED | `SubscriptionPauseScheduleChanged` (new) |
| subscription 12 REVOKED | `SubscriptionRevoked` |
| subscription 13 EXPIRED | `SubscriptionExpired` |
| subscription 17 ITEMS_CHANGED, 21 PLAN_TRANSITION_UPDATED | `SubscriptionPlanChanged` |
| subscription 18 CANCELLATION_SCHEDULED | `SubscriptionRenewalDisabled` |
| subscription 20 PENDING_PURCHASE_CANCELED | `SubscriptionPendingPurchaseCanceled` (new) |
| one-time 1 PURCHASED | `PurchaseCompleted` |
| one-time 2 CANCELED | `PurchaseCanceled` (new) |
| voided (any `productType`, any `refundType`) | `Refunded` |
| pending refund review | `RefundReviewRequested` (new) |
| test | `Test` |
| any other code or block (14–16, future codes) | `Unknown` (raw values kept) |

A table-driven test covers every row, and one test checks that each documented code maps to a
member other than `Unknown`.

### 4.2 Architecture table

Section 10 updates "subscription 1–13, 19, 20" to the documented list and adds the pending refund
review block.

## 5. Behavior

### 5.1 PushTokenVerifier

Order of checks (`SignatureVerificationException` with the `VerificationFailure` in brackets):

1. `PushAudience` or `PushServiceAccountEmail` is empty → `StoreConfigurationException` (the
   validator allows "both empty" for pull-only hosts).
2. Header missing, not `Bearer <token>` (scheme case-insensitive), or longer than 8 KiB →
   [`MalformedData`].
3. Decode the JWT header with `System.Text.Json`: `alg` must be `RS256` [`UnsupportedAlgorithm`].
   This rejects `none`, `HS256` and `ES256` before `Google.Apis.Auth` sees the token. (PR-A) The
   header and the claims are also parsed with the `Google.Apis.Auth` serializer here; a claim of
   the wrong type is [`MalformedData`]. So every later error is a token error or a key error.
4. `JsonWebSignature.VerifySignedTokenAsync(token, options)` with `TrustedIssuers =
   ["https://accounts.google.com", "accounts.google.com"]`, `TrustedAudiences = [PushAudience]`,
   `IssuedAtClockTolerance = ExpiryClockTolerance = 60 s` (architecture, Clock skew),
   `CertificatesUrl = PushCertificatesUrl` (null = Google default), `HttpClientFactory` = the
   adapter (5.5). `InvalidJwtException` → [`InvalidSignature`] (signature, issuer, audience,
   expiry; the library does not tell them apart, and the message is not parsed).
   `HttpRequestException` or a timeout while it reads the keys → `StoreApiException(Store.GooglePlay,
   isTransient: true)` (fail closed). Caller cancellation propagates. (PR-A) A key document that is
   not a valid JWKS is also a transient `StoreApiException`.
   (PR-A) `aud` is checked again here: `Google.Apis.Auth` 1.78.0 reads an `aud` array as an empty
   list and then accepts any audience (and a missing `aud`). `aud` must be `PushAudience`, or a
   non-empty array in which every value is `PushAudience` [`InvalidSignature`].
5. Decode the verified payload part with `System.Text.Json` (internal `PushTokenClaims`: `email`,
   `email_verified` as bool or `"true"`). This avoids a `Newtonsoft.Json` attribute in our code.
   `email` must equal `PushServiceAccountEmail` (ordinal, ignore case) and `email_verified` must be
   true [`AppIdentityMismatch`].
6. The token and the claims never go into a log or an exception message.

Keys: `Google.Apis.Auth` caches the Google keys in memory and refreshes them every hour (ADR-0001
allows a cache of Google keys).

### 5.2 PlayDeveloperApiClient

- Absolute URIs from `ApiBaseUrl` + `androidpublisher/v3/applications/{packageName}/...` (no
  `BaseAddress`), every path segment escaped with `Uri.EscapeDataString`. Purchase token and
  product ID: not empty, at most 4 KiB, else `ArgumentException`.
- Authorization: `Bearer` access token from `IAccessTokenProvider` (scope 2.1). The provider is
  built once from `ServiceAccountJson` with `CredentialFactory.FromJson<ServiceAccountCredential>`,
  then `.ToGoogleCredential().CreateScoped(scope).CreateWithHttpClientFactory(adapter)` (5.5). The
  exact call to get the token from the scoped credential (`ITokenAccess`) is confirmed in PR-B.
  `Google.Apis.Auth` caches and refreshes the token (ADR-0001). No `ServiceAccountJson` →
  `StoreConfigurationException` on the first call.
- Token endpoint errors: `TokenResponseException` → `StoreApiException(isTransient: false,
  ErrorCode = error code from the response, for example invalid_grant)`; `HttpRequestException` or
  timeout → transient. The message never has the key or the assertion.
- Acknowledge sends `{}` with `Content-Type: application/json`; a 2xx with or without a body is
  success.
- Default `HttpClient.Timeout` 30 s; the host changes it or adds a resilience handler through
  `configureHttpClient`. The library does not retry. `RedactLoggedHeaders(_ => true)` on the typed
  client and on the auth client, as in the App Store package.
- Error mapping (`StoreApiException`, `Store.GooglePlay`, `ErrorCode` = `error.errors[0].reason`,
  else `error.status`):

  | Result | `IsTransient` | Notes |
  |---|---|---|
  | 2xx | — | deserialize with the source-generated context |
  | 400, 401, 403, 404, 409, 410 | false | 410 = the token is too old; 403 often = the service account has no access in Play Console (XML docs say so) |
  | 408, 429 | true | `RetryAfter` from `Retry-After` |
  | 5xx | true | |
  | `HttpRequestException`, timeout without caller cancellation | true | inner exception kept |
  | invalid JSON or empty body in a 2xx for a GET | false | |

- Logs: event ID, endpoint name, status code, duration. No purchase token, no access token, no body.

### 5.3 GooglePlayVerifier

- `proof.Store` must be `Store.GooglePlay`, else `StoreConfigurationException` (as App Store).
- `VerifySubscriptionAsync`: `GetSubscriptionAsync(proof.Token)` → `ToSubscriptionSnapshot` →
  environment check: `testPurchase` present → `Sandbox`; not in `AcceptedEnvironments` →
  `SignatureVerificationException(EnvironmentNotAccepted)`. No product check (App Store plan Q4);
  the XML docs and README say "grant from `ProductIds`".
- `VerifyPurchaseAsync`: `GetProductPurchaseAsync(proof.Token)` → `proof.ProductId` must equal the
  `productId` of a line item, else `SignatureVerificationException(ProductMismatch)` (App Store plan
  Q4) → environment check (`testPurchaseContext`) → `ToPurchaseSnapshot`.
- `AcknowledgeSubscriptionAsync(token)`: get the subscription; already acknowledged → return;
  state `PENDING` → `InvalidOperationException` (Q2; caller misuse, written in the XML docs); else
  acknowledge with the `productId` of the first line item (Google's value, not the proof's).
- `AcknowledgePurchaseAsync(productId, token)`: get the purchase; product check as above; already
  acknowledged → return; `PENDING` → `InvalidOperationException` (Q2); else acknowledge with
  `productId`.
- `AcknowledgeAsync(proof)` (the interface method; the proof does not say which kind): call
  `GetSubscriptionAsync`; on success, continue as `AcknowledgeSubscriptionAsync`. On a
  non-transient 4xx, call `GetProductPurchaseAsync` and continue as `AcknowledgePurchaseAsync`
  with `proof.ProductId`. When both fail, throw the second exception. A transient error stops the
  probe and propagates. Hosts that know the kind call the two typed methods (one GET fewer). Q1.
- The GET before the acknowledge makes the call idempotent: a second call does not reach the
  acknowledge endpoint. A race (two hosts at once) can still get a 4xx from Google; it propagates.

### 5.4 Mapping rules

Subscription (`ToSubscriptionSnapshot`):

| Snapshot field | Rule |
|---|---|
| `Status` | `PENDING` → `Pending`; `ACTIVE` → `Active`; `CANCELED` → `Active` (with `AutoRenews = false`; `GrantsAccess` uses `ExpiresAt`, which can be in the past after a cancel during account hold); `IN_GRACE_PERIOD` → `GracePeriod`; `ON_HOLD` → `OnHold`; `PAUSED` → `Paused`; `EXPIRED` → `Expired`; `PENDING_PURCHASE_CANCELED` → `Expired` (no access was granted; Q6); `UNSPECIFIED`, missing or new → `Unknown` |
| `SubscriptionId` | the purchase token (input) |
| `ProductIds` | `lineItems[].productId`, in order, without duplicates |
| `ExpiresAt` | the latest `lineItems[].expiryTime` |
| `GracePeriodEndsAt` | `ExpiresAt` when the status is `GracePeriod` (Google extends `expiryTime` during the grace period, 2.1); else null |
| `StartedAt` | `startTime` |
| `LatestTransactionId` | `latestSuccessfulOrderId` of the line item with the latest `expiryTime`; fallback `latestOrderId` when present |
| `LinkedPurchaseToken` | `linkedPurchaseToken` |
| `AutoRenews` | any line item has `autoRenewingPlan.autoRenewEnabled == true` (prepaid → false) |
| `RenewalProductId` | `planTransitionDetails.productId` when its `transitionState` is `SCHEDULED`, else `deferredItemReplacement.productId`, else null |
| `OfferType` | line item with the latest expiry: `signupPromotion` present → `OfferCode`; else `offerPhase.freeTrial` or `introductoryPrice` → `Introductory`; `basePrice` → `None`; `prorationPeriod` → `None`; no phase → `None`; another phase → `Unknown` |
| `Price`, `Currency` | `autoRenewingPlan.recurringPrice` (`units + nanos / 1e9`, `currencyCode`) of the same line item; prepaid → null. XML docs: the recurring price, without discounts and taxes |
| `AccountToken` | `externalAccountIdentifiers.obfuscatedExternalAccountId` |
| `Ownership` | `Purchased` |
| `IsAcknowledged` | `acknowledgementState == ACKNOWLEDGEMENT_STATE_ACKNOWLEDGED` |
| `RevocationReason` | `None`. The mapper never returns `Revoked` or `Refunded`, so it never sets a reason; only the notification override below sets it. Apple's `AppIssue` has no Google value |
| `Environment` | `testPurchase` present → `Sandbox`, else `Production` |

Notification override (Q4): Google keeps `EXPIRED` after a revoke (2.1). The override sets
`Status` and `RevocationReason` together, so the snapshot matches what the App Store mapper
produces for a revoked or refunded subscription:

- RTDN 12 (REVOKED) and the resolved status is `Expired` → `Status = Revoked`.
- Voided subscription purchase with `refundType = 1` and the resolved status is `Expired` →
  `Status = Refunded`. (PR-B) A voided notification is per order: a developer can refund one
  renewal order without a revoke, and the subscription then stays `ACTIVE` or `CANCELED`. A live
  status is kept, so the host does not remove paid access.
- In both cases `RevocationReason` = `Other` when `canceledStateContext` has
  `developerInitiatedCancellation` or `systemInitiatedCancellation`, else `Unknown`.

The mapper stays pure; the parser applies the override with `with { Status = ..., RevocationReason = ... }`.
A direct `VerifySubscriptionAsync` call on a revoked subscription returns `Expired` with
`RevocationReason.None`, because the resource has no revoke flag. The XML docs of
`VerifySubscriptionAsync` say so. Tests: one for the `Revoked` override and one for the
`Refunded` override, each with a check of `RevocationReason` (both reason branches); one test
that a direct verify returns `Expired` and `None`.

One-time purchase (`ToPurchaseSnapshot`):

| Snapshot field | Rule |
|---|---|
| `State` | `PENDING` → `Pending`; `CANCELLED` → `Canceled`; `PURCHASED` → `Purchased`, but `Refunded` when every line item has `refundableQuantity == 0` and `quantity > 0`; missing or new → `Unknown`. The state after a full refund is unverified (2.1); the PR confirms it, and the `refundableQuantity` rule covers both answers |
| `LineItems` | `productLineItem[]` → `LineItem(ProductId, Quantity = quantity ?? 1, PurchaseOptionId, OfferId)` |
| `TransactionId` | `orderId` (may be null) |
| `PurchaseToken` | the token (input) |
| `PurchasedAt` | `purchaseCompletionTime` |
| `AccountToken` | `obfuscatedExternalAccountId` |
| `Ownership` | `Purchased` |
| `IsAcknowledged` | `acknowledgementState == ACKNOWLEDGEMENT_STATE_ACKNOWLEDGED` |
| `Environment` | `testPurchaseContext` present → `Sandbox`, else `Production` |

Times: `GoogleTime.Parse` reads RFC 3339 with 0–9 fractional digits and truncates to 100 ns.
A value that cannot be read → `StoreApiException(isTransient: false)` ("invalid body"), never a
silent null.

### 5.5 HTTP for `Google.Apis.Auth`

`Google.Apis.Auth` has its own HTTP stack. `GoogleHttpClientFactoryAdapter` derives from
`Google.Apis.Http.HttpClientFactory`. It overrides `CreateHandler` to return a handler from
`IHttpMessageHandlerFactory.CreateHandler("StoreBilling.GooglePlay.Auth")`, so the token endpoint
and the key download use a named client with redacted headers that the host can configure.

`IHttpMessageHandlerFactory` returns only the handler pipeline. `HttpClient.Timeout` set with
`ConfigureHttpClient` is a property of the `HttpClient`, so it does not reach Google's stack.
Google wraps the handler in its own `ConfigurableMessageHandler` and `ConfigurableHttpClient`
(default timeout 100 s, and its own retry and back-off). The adapter therefore sets both
explicitly on the client that Google creates:

- Timeout: (PR-A) `HttpClientFactory.CreateHttpClient` is not virtual in 1.78.0, so the adapter
  implements `Google.Apis.Http.IHttpClientFactory` directly. It builds the
  `ConfigurableMessageHandler` and the `ConfigurableHttpClient` itself (as Google's factory does)
  and sets `Timeout = 30 s` on the client.
- Retries: it sets `NumTries = 1` after the initializers run. With one try, Google's back-off
  handlers neither wait nor retry (`SupportsRetry` is false), so the library does not retry (5.2).
- Dispose: (PR-A) Google disposes its client after each key download, and that disposes the inner
  handler. The adapter wraps the factory handler in a handler that never disposes it.

Tests (7.3): a key endpoint that never answers fails after about 30 s of fake time or wall time
(not 100 s), and a key endpoint that returns 500 gets exactly one request. The same two tests run
for the token endpoint (7.4). Risk: Google's `ConfigurableHttpClient` may dispose the inner
handler, and the factory owns it (section 11, row 2).

### 5.6 GooglePlayNotificationParser

`ParsePushAsync(body, authorizationHeader)`:

1. `PushTokenVerifier.VerifyAsync(authorizationHeader)` first; no body parsing before the token is
   valid.
2. Body larger than 64 KiB → [`MalformedData`]. Parse the wrapped envelope; `message.data`,
   `message.messageId` (or `message_id`), `message.publishTime` (or `publish_time`) are required
   [`MalformedData`].
3. Base64-decode `data`, then continue as `ParseMessageAsync`.

`ParseMessageAsync(messageId, data, publishTime)` (pull; no token, the host trusts its Pub/Sub
client):

1. Parse `DeveloperNotification` [`MalformedData`]. More than one block → [`MalformedData`]
   (Google says the blocks are mutually exclusive; fail closed, as Apple's notification blocks).
2. `packageName` must equal `PackageName` [`AppIdentityMismatch`].
3. Kind (4.1). `NotificationId = messageId`, `SentAt = eventTimeMillis` (event time, for ordering;
   `PublishTime` is a separate field), `ProductId = sku` for one-time.
4. `ResolveState = true` and the block has a purchase token: subscription → `GetSubscriptionAsync`;
   one-time → `GetProductPurchaseAsync`; voided → by `productType`. Then map, apply the override
   (5.4), and set `Environment` from the snapshot. Test and pending refund review: no call. Both
   overrides (`Revoked`, `Refunded`) apply only when the fresh state is `Expired`; a refund of one
   order of a live subscription keeps the live status.
5. Errors in step 4: transient → propagate, so the host returns non-2xx and Pub/Sub redelivers.
   Non-transient for a voided notification (the token can be too old, 410) → log, return the
   notification without a snapshot. Non-transient for other kinds → propagate.
6. The environment check of 5.3 also applies: a test purchase when Sandbox is not accepted →
   [`EnvironmentNotAccepted`].

### 5.7 Options validation (`ValidateOnStart`)

- `PackageName` required.
- `AcceptedEnvironments` not `None`.
- `ServiceAccountJson`: when set, `CredentialFactory.FromJson<ServiceAccountCredential>` must read
  it (message without content: "ServiceAccountJson is not a service account key"). When
  `ResolveState` is true, it is required.
- `PushAudience` and `PushServiceAccountEmail`: both or none; the email must contain `@`.
- `ApiBaseUrl` (and `PushCertificatesUrl` when set) absolute https.

### 5.8 DI and lifetimes

`AddGooglePlay` registers: options + validator + `ValidateOnStart`; `GoogleAccessTokenProvider`
(singleton; holds the credential and its token cache); `PushTokenVerifier` (singleton);
the named client `StoreBilling.GooglePlay.Auth` (timeout 30 s, redacted headers); the typed client
`PlayDeveloperApiClient` (timeout 30 s, redacted headers; `configureHttpClient` applies to it);
`GooglePlayVerifier` transient as itself (`TryAddTransient<GooglePlayVerifier>()`, as the App Store
package does with `AppStoreVerifier`, so a host can resolve it for the typed acknowledge
methods), as `IStoreVerifier`, and keyed `Store.GooglePlay` (the two interface registrations
resolve the concrete type);
`IGooglePlayNotificationParser` transient (it uses the typed client). A test resolves the verifier
twice: different clients, the same token provider. A DI test also resolves `GooglePlayVerifier`
directly and calls a typed acknowledge method.

## 6. Files and PR split

Each PR builds, passes `lint`, `test`, `content-check` and `security`, and is useful alone.

### PR-A: raw models, push verification, core kinds

```text
src/StoreBilling/NotificationKind.cs                     + 6 members (3.1); PublicAPI.Unshipped.txt
src/StoreBilling.GooglePlay/StoreBilling.GooglePlay.csproj + Google.Apis.Auth 1.78.0,
                                 Microsoft.Extensions.Http 8.0.1, .Options 8.0.2,
                                 .Logging.Abstractions 8.0.3; InternalsVisibleTo tests; Description
src/StoreBilling.GooglePlay/GooglePlayOptions.cs
src/StoreBilling.GooglePlay/Models/*.cs                  (raw models, 3.2)
src/StoreBilling.GooglePlay/Serialization/GooglePlayJsonContext.cs, GoogleTime.cs, GoogleMoney.cs
src/StoreBilling.GooglePlay/Verification/PushTokenVerifier.cs, PushTokenClaims.cs
src/StoreBilling.GooglePlay/Http/GoogleHttpClientFactoryAdapter.cs
src/StoreBilling.GooglePlay/Logging/GooglePlayLog.cs
src/StoreBilling.GooglePlay/PublicAPI.Unshipped.txt
tests/StoreBilling.GooglePlay.Tests/ (+ StoreBilling.slnx): TestOidc/*, Models/*, Verification/*
docs/adr/0005-*.md        consequences: endpoints and AOT confirmed (2.1, 2.4)
docs/adr/0003-*.md        note: Google.Apis.Auth brings Newtonsoft.Json and System.Management
CHANGELOG.md
```

### PR-B: API client, mapper, facades, notifications, DI

```text
src/StoreBilling.GooglePlay/Api/PlayDeveloperApiClient.cs, IAccessTokenProvider.cs,
                                GoogleAccessTokenProvider.cs
src/StoreBilling.GooglePlay/Models/GoogleErrorResponse.cs, PubSubPushEnvelope.cs (internal)
src/StoreBilling.GooglePlay/Mapping/GooglePlayMapper.cs
src/StoreBilling.GooglePlay/GooglePlayVerifier.cs
src/StoreBilling.GooglePlay/Notifications/IGooglePlayNotificationParser.cs,
                                         GooglePlayNotificationParser.cs, GooglePlayNotification.cs
src/StoreBilling.GooglePlay/DependencyInjection/GooglePlayStoreBillingBuilderExtensions.cs,
                                               GooglePlayOptionsValidator.cs
tests/StoreBilling.GooglePlay.Tests/Api/*, Mapping/*, Notifications/*, DependencyInjection/*,
                                    Fakes/FakeHttpMessageHandler.cs
README.md                 Google Play section + end-to-end sample for both stores
docs/architecture.md      corrections (section 10)
CHANGELOG.md
```

### PR-C: release 0.1.0 preparation (section 9)

```text
src/*/PublicAPI.Shipped.txt, PublicAPI.Unshipped.txt   move all entries to Shipped
CHANGELOG.md              [Unreleased] → [0.1.0] - <date>; compare links
.github/workflows/release.yml   checks listed in section 9
Directory.Build.props     EnablePackageValidation (no baseline for the first release)
README.md                 install lines, status "0.1.0"
docs/plans/google-play.md status DONE
```

The tag `v0.1.0` is a maintainer action after PR-C merges.

## 7. Test strategy

### 7.1 General

xUnit, no assertion library, `FakeTimeProvider` (test-only, as in the App Store tests). Synthetic
values only: `com.example.app`, `premium_monthly`, `lifetime_unlock`, tokens like
`test-token-0001`, order IDs `GPA.0000-0000-0000-00001`. No real service account key, no real
token. Gitleaks must stay green: keys are generated at test run time, never committed.

### 7.2 Fake HTTP

`FakeHttpMessageHandler` (as in the App Store tests) returns recorded-shape JSON written by hand
from the discovery schema. It records the request (method, URI, headers, body) for assertions.

### 7.3 OIDC tokens without network

`Google.Apis.Auth` validation runs for real in the tests, offline:

1. `TestOidc` creates an RSA 2048 key at test run time and a JWKS document
   (`{ "keys": [ { "kty": "RSA", "alg": "RS256", "use": "sig", "kid", "n", "e" } ] }`).
2. It signs tokens (`RS256`, header `kid`) with claims chosen per test.
3. The test sets `GooglePlayOptions.PushCertificatesUrl` (internal) to a unique URL per test, for
   example `https://certs.test/{guid}`, so the static key cache of `Google.Apis.Auth` never mixes
   tests.
4. The test registers the named client `StoreBilling.GooglePlay.Auth` with a primary handler that
   serves the JWKS for that URL. The adapter (5.5) gives this handler to `Google.Apis.Auth`. No
   request leaves the process; a handler that throws on any other host proves it.
5. Time: `Google.Apis.Auth` uses the system clock (its `Clock` is internal). Tokens use
   `iat = now`, `exp = now + 1 h`. Expiry tests use `exp = now - 5 min` (outside the 60 s
   tolerance) and `exp = now - 30 s` (inside, accepted). No test depends on a fixed date.

The JWKS format that `Google.Apis.Auth` reads (JWKS vs. PEM map) is confirmed in PR-A: it reads
only a JWKS (`keys` with `n` and `e`); `TestOidc` serves that format.

Cases: valid token; missing header; wrong scheme; header too long; `alg` `none`, `HS256`,
`ES256`; bad signature; unknown `kid`; other key; wrong `aud`; wrong `iss`; both trusted `iss`
values; expired (outside and inside tolerance); `iat` in the future; wrong `email`;
`email_verified` false, missing, `"true"` string; key endpoint returns 500 → transient
`StoreApiException` after one request only (no Google-side retry); key endpoint timeout (30 s, not
Google's 100 s default; 5.5); push options not set → `StoreConfigurationException`;
the token never appears in an exception message or a captured log.

### 7.4 Service account access token without network

- Unit tests of `PlayDeveloperApiClient` use a fake `IAccessTokenProvider` (internal seam).
- Two tests drive the real `GoogleAccessTokenProvider`: the test builds a service account JSON with
  a key generated at run time and `token_uri` set to a fake host; the auth handler returns
  `{ "access_token", "expires_in", "token_type" }`. Checks: the API request has
  `Authorization: Bearer <token>`; a second call reuses the token (one token request); the token
  request has the scope `androidpublisher`; a 400 `invalid_grant` → non-transient
  `StoreApiException`. Whether `CredentialFactory` uses `token_uri` from the JSON is confirmed in
  PR-B (unverified); if not, the test sets `TokenServerUrl` through an internal hook.

### 7.5 Other cases

- **Raw models:** every sample from the RTDN reference (rewritten with neutral values);
  `eventTimeMillis` as string and as number; unknown fields and unknown enum strings are kept or
  ignored without an error; `ToString()` hides tokens.
- **Time and money:** 0/3/6/9 fractional digits, `Z` and offsets, invalid values; `units`
  negative, `nanos` sign, large values.
- **API client:** URL and method per endpoint; escaping of a token with `/`, `+`, `=`; scope;
  400/401/403/404/409/410 non-transient with `ErrorCode`; 408/429 (+ `Retry-After`) and 5xx
  transient; network error; timeout; caller cancellation; invalid JSON; error body without
  `errors[]`; no credentials → `StoreConfigurationException`; no token or key in logs.
- **Mapper:** one row per `subscriptionState`; bundles with several line items; prepaid; offer
  phases and promotions; price conversion; plan transition and deferred replacement; test purchase;
  each acknowledgement state; one-time state per `purchaseState`; full and partial refund through
  `refundableQuantity`; several line items.
- **Facade:** wrong store; product mismatch for one-time; no check for subscriptions; test purchase
  with Sandbox not accepted; acknowledge: already acknowledged (no POST), pending
  (`InvalidOperationException`), subscription path, one-time path through the probe, both GETs
  fail, transient error stops the probe.
- **Parser:** push and pull for each block; token checked before the body is read (a bad token with
  a bad body → token error); body too large; missing `messageId`; snake_case fields; two blocks;
  wrong package; `ResolveState` true and false; revoke override; voided full refund override;
  voided with 410 → notification without snapshot; transient error propagates.
- **DI:** the container builds; each validator rule; only one of the push fields; `ResolveState`
  without credentials; keyed service; composite dispatches to Google Play; lifetimes (5.8).
- Coverage target: ≥ 90% lines for `Verification/`, `Api/` and `Mapping/`.

## 8. AOT and trimming

- `StoreBilling.GooglePlay` does not set `IsAotCompatible` (it is not in the condition in
  `Directory.Build.props`). Reason (verified, 2.4): `Google.Apis.Auth` → `Google.Apis.Core` →
  `Newtonsoft.Json`, which uses reflection. Our own JSON code is source-generated, so the package
  can become AOT-compatible when `Google.Apis.Auth` drops `Newtonsoft.Json`.
- README and the package description say: "not AOT-compatible; brings `Newtonsoft.Json` through
  `Google.Apis.Auth`".
- A host that publishes with AOT and references the package gets the trim warnings from Google's
  packages; the README says so.

## 9. Release 0.1.0 checklist (#4, final part)

Before PR-C:

- [x] #2, #3 and all other tasks of #4 are closed; PR-A and PR-B merged.
- [x] `cross-platform.yml` run by hand on `main` is green (Linux, Windows, macOS × `net8.0`,
      `net10.0`); this also closes App Store plan risk row 1 (Windows). Run 47288255081 on
      2026-12-04: all six jobs green.
- [x] `dotnet pack` gives exactly `StoreBilling`, `StoreBilling.AppStore`, `StoreBilling.GooglePlay`
      (+ `.snupkg`); each has `README.md`, license expression MIT, repository URL, Source Link, XML
      docs. Check with `dotnet pack` and an unzip of each package.
- [x] Package IDs are free on nuget.org (checked 2026-12-03 and 2026-12-04: all three return 404). Optional: ask
      for the ID prefix reservation `StoreBilling`.

PR-C content:

- [x] Move every line of `PublicAPI.Unshipped.txt` to `PublicAPI.Shipped.txt` (three packages);
      Unshipped keeps only `#nullable enable`.
- [x] `CHANGELOG.md`: `## [0.1.0] - YYYY-MM-DD`, an empty `## [Unreleased]`, compare links.
- [x] `release.yml`:
  - the 3-OS × 2-framework test matrix stays a `needs` of `publish` (already there);
  - add a step that fails when the tag version has no `## [x.y.z]` section in `CHANGELOG.md`;
  - add a step that fails when the tagged commit is not on `main`;
  - keep `check-content.sh` before `pack`; add `dotnet list package --vulnerable` as in CI;
  - pin the actions to commit SHAs (as gitleaks in CI; in `release.yml` all actions);
  - attach the `.nupkg` files to a GitHub release with the CHANGELOG section as notes
    (`permissions: contents: write` on that job only).
- [x] `EnablePackageValidation` in `Directory.Build.props` (no baseline for 0.1.0; 0.2.0 uses 0.1.0
      as the baseline).

Repository settings (maintainer, not in a PR):

- [x] GitHub environment `nuget` with a required reviewer and the tag rule `v*`.
- [ ] nuget.org trusted publishing (OIDC) instead of a stored API key (owner decision, 2026-12-04;
      replaces the first answer to Q5): a trusted-publishing policy on nuget.org for the
      repository `YuraBerez/store-billing-dotnet`, workflow `release.yml`, environment `nuget`,
      and the repository variable `NUGET_USER` (the nuget.org profile name). The publish job gets
      `id-token: write` and a short-lived key from `NuGet/login`. A new policy can be active for 7
      days only until the first publish.
- [ ] Required checks on `main` stay `lint`, `test`, `content-check`, `security`.

Release:

- [ ] The maintainer pushes the tag `v0.1.0` on the merge commit of PR-C; the workflow waits for
      the approval of the `nuget` environment, then publishes; check the three packages on
      nuget.org and install them in an empty `net8.0` and `net10.0` project.
- [ ] Close #4.

## 10. Changes to the architecture text and ADRs (in the PRs named)

1. (PR-B) Notifications: "subscription 1–13, 19, 20" → the documented list (2.2); add the pending
   refund review block and the new `NotificationKind` members.
2. (PR-B) `SubscriptionSnapshot` table, Google column: `LatestTransactionId` = line item
   `latestSuccessfulOrderId` (`latestOrderId` is not in the schema); grace end = `expiryTime`
   during the grace period; `Price` = `recurringPrice`.
3. (PR-B) `ParseMessageAsync`: `data` is the decoded message data.
4. (PR-B) Cross-cutting "Time": `TimeProvider` everywhere except the OIDC token time check inside
   `Google.Apis.Auth` (its clock is internal).
5. (PR-B) Google Play `AcknowledgeAsync` finds the kind with a GET (5.3) and is idempotent.
6. (PR-A) ADR-0005 consequences: both acknowledge endpoints confirmed (2.1); AOT checked (2.4);
   credentials through `CredentialFactory`, not the obsolete `GoogleCredential.FromJson`.
7. (PR-A) ADR-0003: `Google.Apis.Auth` brings `Google.Apis`, `Google.Apis.Core`, `Newtonsoft.Json`
   and `System.Management` transitively; no other direct dependency.

## 11. Risks

| Risk | Mitigation |
|---|---|
| `Google.Apis.Auth` checks token time with the system clock | Documented (10.4); tests use relative times; our own checks use no clock |
| The adapter gives a factory-owned handler to Google's `ConfigurableHttpClient`, which may dispose it | (PR-A) Google disposes it; the adapter wraps it in a non-disposing handler. Tests: two key downloads on one factory, and a dispose test on the adapter |
| Static key cache in `Google.Apis.Auth` mixes tests | Unique `PushCertificatesUrl` per test |
| `Newtonsoft.Json` or `System.Management` gets a CVE | NuGetAudit and the `security` job fail; update `Google.Apis.Auth` |
| Google changes RTDN codes or adds blocks | `Unknown` with raw values; the parser does not fail on an unknown block |
| The acknowledge probe misreads an error | Only non-transient 4xx continue the probe; typed methods avoid the probe |
| The state after a one-time refund is unverified | `refundableQuantity` rule works for both answers |
| Google error `reason` strings change | Mapping uses HTTP status only; `ErrorCode` is information |
| Personal data in `subscribeWithGoogleInfo` | Not modeled, so it is never deserialized or logged |
| A public option exposes test hooks | `PushCertificatesUrl` is internal |

## 12. Decisions and open points

### 12.1 Owner decisions (Q1–Q6, closed)

- **Q1. `AcknowledgeAsync` and the purchase kind.** `AcknowledgeAsync(proof)` does one GET probe to
  find the kind (5.3). `GooglePlayVerifier` also has the typed `AcknowledgeSubscriptionAsync` and
  `AcknowledgePurchaseAsync`, which skip the probe. No core change.
- **Q2. Acknowledge a pending purchase.** It throws `InvalidOperationException` (caller misuse).
  The XML docs of all acknowledge methods say so.
- **Q3. Credentials.** `ServiceAccountJson` only in 0.1.0. Application default credentials and
  workload identity can come later as an additive option.
- **Q4. Revoked and refunded subscriptions.** As recommended: the parser sets `Revoked` (RTDN 12)
  and `Refunded` (voided, full refund), and sets `RevocationReason` with `Status` (5.4). A direct
  `VerifySubscriptionAsync` returns `Expired`.
- **Q5. NuGet publishing.** nuget.org trusted publishing (OIDC) from `release.yml` in the GitHub
  `nuget` environment with required manual approval; no long-lived API key (changed on 2026-12-04
  from a stored `NUGET_API_KEY`). The maintainer pushes the `v0.1.0` tag.
- **Q6. `PENDING_PURCHASE_CANCELED`.** A canceled pending purchase maps to `Expired` (no access was
  granted); the raw state stays on the raw model.

### 12.2 Unverified points to confirm in the PRs

- **PR-A (confirmed):** `Google.Apis.Auth` 1.78.0 caches the Google keys in one static cache with
  the `CertificatesUrl` string as the key, for one hour. Test `Keys_are_cached_per_url`: two URLs
  with different keys do not share keys, and each URL is read once.
- **PR-A (confirmed):** adapter timeout and single try (5.5). Tests: the created client has a
  30-second timeout and `NumTries = 1`; a key endpoint that does not answer fails at the adapter
  timeout (a 300 ms timeout in the test, not Google's 100 s); a 500 or a network error gets
  exactly one request, also with Google's back-off initializer. The token endpoint uses the same
  adapter; its tests come with PR-B (7.4).
- **PR-A (found):** the `aud` array behavior of `Google.Apis.Auth` (5.1 step 4); the library checks
  `aud` itself.
- **PR-B (confirmed):** `CredentialFactory.FromJson<ServiceAccountCredential>` uses `token_uri` from
  the JSON, so the tests drive the real token flow against a fake endpoint without an internal hook.
  The token comes from `ToGoogleCredential().CreateScoped(scope).CreateWithHttpClientFactory(adapter)`
  through `ITokenAccess.GetAccessTokenForRequestAsync`; the assertion has the `androidpublisher`
  scope, and a second call uses the cached token.
- **PR-B (found):** the token refresh of `Google.Apis.Auth` (`TokenRefreshManager`) tries a request
  three times after a cancellation that the caller did not ask for (a 30-second timeout would take
  90 seconds). Network errors and error statuses get one try. The adapter (5.5) therefore applies
  the time limit in its handler and throws `HttpRequestException` with an inner
  `TimeoutException`; `ConfigurableHttpClient.Timeout` is infinite. The handler buffers the body
  inside the limit, so a body that stalls also times out. Tests: one token request after a timeout,
  one key request after a timeout, a stalled body, caller cancellation still propagates.
- **PR-B (found):** the default `IHttpClientFactory` loggers write the request URI at Information,
  and the purchase token is a path segment. `AddGooglePlay` removes them (`RemoveAllLoggers`) from
  the API client and the auth client; the clients write their own events without the token.
- **PR-B (found):** a token endpoint 5xx gives `TokenResponseException` with the status, so the
  provider maps 408, 429 and 5xx (and no status) to transient, other statuses to non-transient
  (5.2 said "non-transient" for every `TokenResponseException`). A corrupt key in the JSON throws
  `NotSupportedException`; it is a configuration error too.
- **PR-B (found):** `voidedpurchases.list` (discovery revision `20261203`): `GET .../purchases/voidedpurchases`
  with `startTime`, `endTime` (ms, at most 30 days back, ignored with a page token), `type` (0
  one-time only, 1 with subscriptions), `includeQuantityBasedPartialRefund`, `maxResults`, `token`.
  `VoidedPurchase` has `purchaseToken`, `orderId`, `purchaseTimeMillis`, `voidedTimeMillis`,
  `voidedSource`, `voidedReason`, `voidedQuantity` and the resource `kind`. It has no product type,
  so the result cannot say "subscription or one-time" (issue #15 asked for it).
- **PR-B (not verifiable offline):** redelivery on non-transient errors for old voided tokens. The
  parser (5.6 step 5) returns a notification without a snapshot for a non-transient error on a
  voided notification, and logs event 4002. A 2xx answer does not lose the refund: the
  notification keeps the purchase token, the order ID, the product type and the refund type in
  `Payload`, so the host can remove access without a snapshot. The real Google answer for a token
  that is too old (410 or 404) needs a test against the live API.
