# Architecture

StoreBilling is a server-side .NET SDK for App Store and Google Play purchases. It answers two
questions for a backend:

1. "Is this purchase real, and what is its state now?" (`ISubscriptionVerifier`)
2. "What does this store notification mean?" (`IStoreNotificationParser`)

It does not store anything and does not decide who gets access. Storage, entitlements,
deduplication of notifications and business rules belong to the host application.

## Goals and non-goals

| Goals | Non-goals |
|---|---|
| Verify that data really comes from Apple or Google | Persist purchases or users |
| Read subscription state from the store APIs | Grant or revoke access in the host app |
| Map both stores to one store-neutral model | Client-side (device) purchase flows |
| Parse store server notifications | Web payments, other stores |
| Read one-time (non-consumable) purchases | Consumables, consumption info, refund requests (after 1.0) |

## Packages

```text
                 host application (storage, entitlements, deduplication)
                       │  ISubscriptionVerifier · IStoreNotificationParser
┌──────────────────────┴───────────────────────────────────────────┐
│ StoreBilling — no dependencies outside the .NET base library     │
│  SubscriptionSnapshot · SubscriptionStatus · PurchaseSnapshot    │
│  StoreNotification · NotificationKind · PurchaseProof · Store    │
│  StoreBillingException hierarchy                                 │
└────────────┬─────────────────────────────────────┬───────────────┘
┌────────────┴──────────────────────┐ ┌────────────┴──────────────────────┐
│ StoreBilling.AppStore             │ │ StoreBilling.GooglePlay           │
│ deps: Microsoft.Extensions.*      │ │ deps: Google.Apis.AndroidPublisher│
│       abstractions only           │ │       .v3, Google.Apis.Auth       │
└───────────────────────────────────┘ └───────────────────────────────────┘
```

`StoreBilling.AspNetCore` (ready-made notification endpoints) comes after 0.1.0.

## Layers inside a store package

Each store package has the same five layers. Every layer is public, so advanced users can skip the
facade and use the raw store data.

| # | Layer | App Store | Google Play |
|---|---|---|---|
| 1 | Raw models | `JwsTransaction`, `JwsRenewalInfo`, `ResponseBodyV2` / notification payload | `SubscriptionPurchaseV2`, `ProductPurchase` (official client), `RtdnMessage` |
| 2 | Verification | `SignedDataVerifier`: JWS `x5c` chain to the bundled Apple root certificates, certificate OID checks, signature (ES256), bundle ID, environment, optional online revocation check | `PushTokenVerifier`: Pub/Sub push OIDC token (issuer, audience, service account email) |
| 3 | Store API client | `AppStoreServerApiClient`: JWT ES256 auth, Production and Sandbox base URLs | `PlayPurchasesClient`: `purchases.subscriptionsv2.get`, `acknowledge`, `products.get` |
| 4 | Mapping | `AppStoreMapper` → `SubscriptionSnapshot` / `PurchaseSnapshot` / `StoreNotification` | `GooglePlayMapper` → same |
| 5 | Facade | `AppStoreVerifier` : `ISubscriptionVerifier`, `IStoreNotificationParser` | `GooglePlayVerifier` : same |

## Core model

```csharp
public sealed record PurchaseProof(Store Store, string ProductId, string Token);
// App Store: Token = signed transaction (JWS) or transaction ID; Google Play: purchase token.

public interface ISubscriptionVerifier
{
    Task<SubscriptionSnapshot> VerifySubscriptionAsync(PurchaseProof proof, CancellationToken ct = default);
    Task<PurchaseSnapshot> VerifyPurchaseAsync(PurchaseProof proof, CancellationToken ct = default);
}

public interface IStoreNotificationParser
{
    Task<StoreNotification> ParseAsync(ReadOnlyMemory<byte> body, IReadOnlyDictionary<string, string> headers,
        CancellationToken ct = default);
}

public sealed record StoreNotification(
    Store Store,
    string NotificationId,          // notificationUUID or Pub/Sub messageId: the host deduplicates on it
    NotificationKind Kind,          // Subscribed, Renewed, RenewalFailed, GracePeriod, Expired, Refunded, Revoked, ...
    DateTimeOffset SentAt,
    bool IsSandbox,
    SubscriptionSnapshot? Subscription,
    PurchaseSnapshot? Purchase,
    object Raw);                    // the store-specific payload
```

`SubscriptionSnapshot` and `SubscriptionStatus` already exist in `StoreBilling`.
`PurchaseSnapshot` describes a one-time purchase: store, product, transaction, purchase time,
`IsRefunded`, `IsSandbox`.

## Cross-cutting decisions

| Topic | Decision | ADR |
|---|---|---|
| State | Stateless. Only caches: Apple and Google certificates, the signed API token | [0001](adr/0001-stateless-library.md) |
| Errors | Exceptions: `SignatureVerificationException`, `StoreApiException` (with `IsTransient`), `StoreConfigurationException`, all derived from `StoreBillingException` | [0002](adr/0002-errors-as-exceptions.md) |
| Dependencies | Core: none. App Store: BCL crypto + `Microsoft.Extensions.*.Abstractions`. Google Play: official Google client only | [0003](adr/0003-dependency-policy.md) |
| Public API | Tracked with `Microsoft.CodeAnalysis.PublicApiAnalyzers`; SemVer; breaking changes listed in `CHANGELOG.md` | [0004](adr/0004-public-api-tracking.md) |
| Time | `TimeProvider` injected everywhere a clock is read | — |
| HTTP | Typed clients through `IHttpClientFactory`; the host adds retries and timeouts on the returned `IHttpClientBuilder` | — |
| Configuration | `AppStoreOptions`, `GooglePlayOptions` with `ValidateOnStart`; the host supplies secrets (key PEM, service account) | — |
| Environments | App Store: try Production, then Sandbox when the API says the data is from Sandbox; the result shows `IsSandbox` | — |
| JSON | `System.Text.Json` with source generators (trimming and Native AOT friendly) | — |
| Logging | `ILogger` with event IDs; tokens, signed data and receipts are never logged | — |
| Targets | `net8.0` and `net10.0` | — |

## Registration

```csharp
services.AddAppStoreBilling(o =>
{
    o.BundleId = "com.example.app";
    o.AppAppleId = 1234567890;          // required in Production
    o.IssuerId = "...";
    o.KeyId = "...";
    o.PrivateKeyPem = configuration["AppStore:PrivateKey"];
});

services.AddGooglePlayBilling(o =>
{
    o.PackageName = "com.example.app";
    o.ServiceAccountJson = configuration["GooglePlay:ServiceAccount"];
    o.PushAudience = "https://example.com/notifications/google-play";
});
```

## Security

- Apple root certificates are embedded in the package; a host can replace them through options.
- A notification or signed transaction is accepted only if the chain, signature, bundle ID or
  package name, and environment all match the options.
- Google Pub/Sub pushes are accepted only with a valid OIDC token for the configured audience and
  service account.
- Never log tokens, signed payloads, purchase tokens or private keys.

## Testing

- A test certificate authority in the test project signs synthetic JWS payloads; tests replace the
  root certificates through options.
- A fake `HttpMessageHandler` returns recorded-shape responses for both store APIs.
- `TimeProvider` fakes control expiry and certificate validity.
- Public test vectors from Apple's MIT-licensed server libraries may be used with attribution
  after a license check.
