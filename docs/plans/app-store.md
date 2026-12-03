# Plan: App Store package (first slice)

Status: APPROVED; PR-A and PR-B merged, PR-C in review
Issues: #2 (App Store), #4 (core model, DI, release; only the parts the App Store package needs)
Source of truth: [architecture](../architecture.md), [ADRs](../adr/README.md). This plan does not
change a decision. When it must, it says so in "Changes to the architecture text" and asks first.

## 1. Scope

In scope:

- Core types in `StoreBilling` that the App Store package needs.
- `StoreBilling.AppStore`: raw models, `SignedDataVerifier`, `AppStoreServerApiClient`,
  `AppStoreMapper`, `AppStoreVerifier`, `AppStoreNotificationParser`, DI.
- `PublicApiAnalyzers` in every package (ADR-0004).

Out of scope: Google Play (#3), `StoreBilling.AspNetCore`, Notification History API, Get Test
Notification Status, consumables, refund and consumption APIs, `verifyReceipt`, the 0.1.0 release.

## 2. Apple protocol facts

Checked on 2026-12-03 against the Apple documentation (JSON render of the pages under
`developer.apple.com/documentation/appstoreserverapi` and `.../appstoreservernotifications`).
"Unverified" means that the fact comes from Apple's open-source App Store Server Libraries or from
general knowledge, not from the API reference. The implementer confirms each unverified fact
before the PR that uses it.

| Fact | Value | Source |
|---|---|---|
| Production base URL | `https://api.storekit.apple.com` | API reference (verified) |
| Sandbox base URL | `https://api.storekit-sandbox.apple.com` | API reference (verified) |
| Get Transaction Info | `GET /inApps/v1/transactions/{transactionId}` → `{ signedTransactionInfo }` | verified |
| Get Transaction History | `GET /inApps/v2/history/{anyTransactionId}?revision=&startDate=&endDate=&productId=&...` → `{ appAppleId, bundleId, environment, hasMore, revision, signedTransactions[] }`, up to 20 per page | verified |
| Get All Subscription Statuses | `GET /inApps/v1/subscriptions/{anyTransactionId}` → `{ data[], environment, appAppleId, bundleId }` | verified |
| Request a Test Notification | `POST /inApps/v1/notifications/test` → `{ testNotificationToken }` | verified |
| JWT header | `alg=ES256`, `kid=<key ID>`, `typ=JWT` | verified |
| JWT claims | `iss`, `iat`, `exp` (at most 60 min after `iat`), `aud=appstoreconnect-v1`, `bid` | verified |
| JWT reuse | Apple says: "Generate a new signed JWT for each new request." | verified |
| Error body | `{ errorCode: int64, errorMessage: string }`; `4040010` = transaction ID not found (permanent) | verified |
| Retryable 404 | `4040002` (`AccountNotFoundRetryableError`) and `4040004` (`AppNotFoundRetryableError`): Apple asks clients to retry | verified (Get All Subscription Statuses reference) |
| Renewal info fields | `JWSRenewalInfoDecodedPayload` has no `bundleId`; it has `environment`, `originalTransactionId`, `appAccountToken`, `signedDate` | verified |
| `revocationType` | `REFUND_FULL`, `REFUND_PRORATED`, `FAMILY_REVOKE` (on `JWSTransactionDecodedPayload`) | verified |
| Transaction `type` | `Auto-Renewable Subscription`, `Non-Consumable`, `Consumable`, `Non-Renewing Subscription` | verified |
| Rate limit | HTTP 429 with a `Retry-After` header; Sandbox limits are 10% of Production | verified |
| `x5c` order | leaf (signing key), intermediate with extension `1.2.840.113635.100.6.2.1`, Apple root | verified |
| Leaf extension OID | `1.2.840.113635.100.6.11.1` | unverified (Apple libraries; the reference only points to the WWDR CPS) |
| `environment` values | `Sandbox`, `Production` | verified |
| `environment` values `Xcode`, `LocalTesting` | data signed by Xcode / StoreKit testing, not by Apple Root CA G3 | unverified (Apple libraries) |
| Subscription `status` | 1 active, 2 expired, 3 billing retry, 4 grace period, 5 revoked | verified |
| `offerType` | 1 introductory, 2 promotional, 3 offer code, 4 win-back, 5 retention | verified (5 is new; the architecture table does not list it) |
| `inAppOwnershipType` | `PURCHASED`, `FAMILY_SHARED`, `ASSIGNED` | verified (`ASSIGNED` is new) |
| Dates | milliseconds since the Unix epoch (int64) | unverified on the field pages; Apple libraries use it |
| `price` | int64 in milliunits of `currency` | unverified on the field page |
| Notification body | `{ signedPayload }`; decoded payload has `notificationType`, `subtype`, `notificationUUID`, `version`, `signedDate`, and exactly one of `data`, `summary`, `externalPurchaseToken`, `appData`, `unclaimInfo` | verified |
| Notification `data` | `appAppleId`, `bundleId`, `bundleVersion`, `consumptionRequestReason`, `environment`, `signedRenewalInfo`, `signedTransactionInfo`, `status` | verified |
| Notification types | `CONSUMPTION_REQUEST`, `DID_CHANGE_RENEWAL_PREF`, `DID_CHANGE_RENEWAL_STATUS`, `DID_FAIL_TO_RENEW`, `DID_RENEW`, `EXPIRED`, `EXTERNAL_PURCHASE_TOKEN`, `GRACE_PERIOD_EXPIRED`, `METADATA_UPDATE`, `MIGRATION`, `OFFER_REDEEMED`, `ONE_TIME_CHARGE`, `PRICE_CHANGE`, `PRICE_INCREASE`, `REFUND`, `REFUND_DECLINED`, `REFUND_REVERSED`, `RENEWAL_EXTENDED`, `RENEWAL_EXTENSION`, `RESCIND_CONSENT`, `REVOKE`, `SUBSCRIBED`, `TEST`, `UNCLAIM_SEATS` | verified |
| Subtypes | `ACCEPTED`, `ACTIVE_TOKEN_REMINDER`, `AUTO_RENEW_DISABLED`, `AUTO_RENEW_ENABLED`, `BILLING_RECOVERY`, `BILLING_RETRY`, `CREATED`, `DECREASE_QUANTITY`, `DOWNGRADE`, `FAILURE`, `GRACE_PERIOD`, `INCREASE_QUANTITY`, `INITIAL_BUY`, `PENDING`, `PRICE_INCREASE`, `PRODUCT_NOT_FOR_SALE`, `RESUBSCRIBE`, `SEATS`, `SUMMARY`, `UPGRADE`, `UNREPORTED`, `VOLUNTARY` | verified |

Note: the architecture text uses no host names. Older Apple samples use
`api.storekit.itunes.apple.com`. The plan uses the hosts in the current reference and makes both
base URLs options, so a host can change them without a release.

## 3. Apple root certificate

- File: `src/StoreBilling.AppStore/Certificates/AppleRootCA-G3.cer` (DER, 583 bytes, public
  certificate, no private key).
- Download from the official Apple PKI page: <https://www.apple.com/certificateauthority/>, link
  "Apple Root CA - G3 Root": <https://www.apple.com/certificateauthority/AppleRootCA-G3.cer>.
- Verify before the commit:

  ```bash
  curl -sSfLO https://www.apple.com/certificateauthority/AppleRootCA-G3.cer
  shasum -a 256 AppleRootCA-G3.cer
  # 63343abfb89a6a03ebb57e9b3f5fa7be7c4f5c756f3017b3a8c488c3653e9179
  openssl x509 -inform DER -in AppleRootCA-G3.cer -noout -subject -dates
  # subject=CN=Apple Root CA - G3, OU=Apple Certification Authority, O=Apple Inc., C=US
  # notBefore=Apr 30 18:19:06 2014 GMT, notAfter=Apr 30 18:19:06 2039 GMT
  ```

  SHA-256 fingerprint: `63:34:3A:BF:B8:9A:6A:03:EB:B5:7E:9B:3F:5F:A7:BE:7C:4F:5C:75:6F:30:17:B3:A8:C4:88:C3:65:3E:91:79`
  (computed from the download on 2026-12-03).
- Embedding: `<EmbeddedResource Include="Certificates\AppleRootCA-G3.cer"
  LogicalName="StoreBilling.AppStore.AppleRootCA-G3.cer" />`. An internal `AppleRootCertificates`
  class loads it once (`X509CertificateLoader.LoadCertificate` on `net10.0`,
  `new X509Certificate2(byte[])` on `net8.0`, behind `#if`).
- A unit test computes the SHA-256 of the embedded resource and compares it with the constant
  above, so a changed file fails the build.
- A host can replace the roots: `AppStoreOptions.RootCertificates` (when it is not empty, only
  these roots are trusted).
- The file is a public certificate that Apple publishes for download. No license text is needed;
  `README.md` names the source URL.

## 4. Public API

All types are in namespace `StoreBilling` (core) or `StoreBilling.AppStore`. Every public member
gets XML docs. Records hide tokens and signed data from `ToString()` (override `PrintMembers`),
because the architecture forbids tokens in logs.

### 4.1 Core (`src/StoreBilling/`)

```csharp
[Flags] public enum StoreEnvironments { None = 0, Production = 1, Sandbox = 2 }
public static class StoreEnvironmentsExtensions
{
    public static bool Includes(this StoreEnvironments set, StoreEnvironment environment);
}

public sealed record PurchaseProof(Store Store, string ProductId, string Token); // ToString hides Token
// XML docs on ProductId: the client sends it, so it is not trusted. For a subscription, the host
// grants access from the snapshot (SubscriptionSnapshot.ProductIds), never from the proof.

public interface ISubscriptionVerifier
{
    Task<SubscriptionSnapshot> VerifySubscriptionAsync(PurchaseProof proof, CancellationToken ct = default);
    Task<PurchaseSnapshot> VerifyPurchaseAsync(PurchaseProof proof, CancellationToken ct = default);
    Task AcknowledgeAsync(PurchaseProof proof, CancellationToken ct = default);
}

public interface IStoreVerifier : ISubscriptionVerifier { Store Store { get; } }

public sealed class CompositeSubscriptionVerifier : ISubscriptionVerifier
{
    public CompositeSubscriptionVerifier(IEnumerable<IStoreVerifier> verifiers);
    // No verifier for proof.Store -> StoreConfigurationException.
}

public enum PurchaseState { Unknown, Pending, Purchased, Canceled, Refunded }
public enum Ownership { Unknown, Purchased, FamilyShared, Assigned }
public enum OfferType { None, Introductory, Promotional, OfferCode, WinBack, Retention, Unknown }
public enum RevocationReason { None, Unknown, Other, AppIssue } // store-neutral (decided); Google values come with #3; the raw value stays on JwsTransaction

public sealed record LineItem
{
    public required string ProductId { get; init; }
    public int Quantity { get; init; } = 1;
    public string? PurchaseOptionId { get; init; }
    public string? OfferId { get; init; }
}

public sealed record PurchaseSnapshot
{
    public required Store Store { get; init; }
    public required StoreEnvironment Environment { get; init; }
    public string? TransactionId { get; init; }
    public string? PurchaseToken { get; init; }                 // hidden in ToString
    public required IReadOnlyList<LineItem> LineItems { get; init; }
    public required PurchaseState State { get; init; }
    public DateTimeOffset? PurchasedAt { get; init; }
    public string? AccountToken { get; init; }
    public Ownership Ownership { get; init; }
    public bool IsAcknowledged { get; init; } = true;
    public bool GrantsAccess() => State == PurchaseState.Purchased;
}

// SubscriptionSnapshot: add the fields from the architecture table that are missing now.
// All new members are optional (not `required`), so the change is additive.
//   string? LatestTransactionId; DateTimeOffset? StartedAt; string? RenewalProductId;
//   OfferType OfferType; decimal? Price; string? Currency; Ownership Ownership;
//   RevocationReason RevocationReason
// XML docs on ProductIds: the host grants access from this list, never from PurchaseProof.ProductId.

public enum NotificationKind { /* see 4.3 */ }

public abstract record StoreNotification
{
    public required Store Store { get; init; }
    public required string NotificationId { get; init; }
    public required NotificationKind Kind { get; init; }
    public required string RawType { get; init; }
    public string? RawSubtype { get; init; }
    public required DateTimeOffset SentAt { get; init; }
    public StoreEnvironment? Environment { get; init; }        // null when the payload has none
}

// ADR-0002
public abstract class StoreBillingException : Exception { /* standard constructors */ }
public sealed class SignatureVerificationException : StoreBillingException
{
    public SignatureVerificationException(VerificationFailure failure, string message, Exception? inner = null);
    public VerificationFailure Failure { get; }
}
public enum VerificationFailure
{
    Unknown, MalformedData, UnsupportedAlgorithm, InvalidCertificateChain, InvalidSignature,
    AppIdentityMismatch, EnvironmentNotAccepted, ProductMismatch,
}
public sealed class StoreApiException : StoreBillingException
{
    public StoreApiException(Store store, string message, bool isTransient, int? statusCode = null,
        string? errorCode = null, TimeSpan? retryAfter = null, Exception? inner = null);
    public Store Store { get; }
    public bool IsTransient { get; }
    public int? StatusCode { get; }
    public string? ErrorCode { get; }      // Apple: numeric errorCode as text; Google: error reason
    public TimeSpan? RetryAfter { get; }
}
public sealed class StoreConfigurationException : StoreBillingException { /* message ctors */ }
```

Messages never contain a token, a JWS, a key or a payload (architecture, Logging).

### 4.2 App Store (`src/StoreBilling.AppStore/`)

```csharp
public sealed class AppStoreOptions
{
    public string BundleId { get; set; } = "";                         // required
    public long? AppAppleId { get; set; }                              // required when Production is accepted
    public string IssuerId { get; set; } = "";                         // API credentials: all three or none
    public string KeyId { get; set; } = "";                            // (see 5.2); a host that only parses
    public string PrivateKeyPem { get; set; } = "";                    // notifications sets none. PKCS#8 P-256 (.p8)
    public StoreEnvironments AcceptedEnvironments { get; set; } = StoreEnvironments.Production | StoreEnvironments.Sandbox;
    public bool EnableOnlineChecks { get; set; }                       // default false
    public TimeSpan OnlineCheckTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public IList<byte[]> RootCertificates { get; } = [];               // empty = embedded Apple Root CA G3
    public Uri ProductionBaseUrl { get; set; } = new("https://api.storekit.apple.com/");
    public Uri SandboxBaseUrl { get; set; } = new("https://api.storekit-sandbox.apple.com/");
}

// Layer 1: raw models. Source-generated System.Text.Json. Store enums stay raw (string / int?),
// so a new Apple value never fails deserialization; the mapper converts them.
public sealed record JwsTransaction { /* every field on the JWSTransactionDecodedPayload page */ }
public sealed record JwsRenewalInfo { /* every field on the JWSRenewalInfoDecodedPayload page */ }
public sealed record NotificationPayload
{
    public string NotificationType; public string? Subtype; public string NotificationUuid;
    public string? Version; public long SignedDate;
    public NotificationData? Data; public JsonElement? Summary; public JsonElement? AppData;
    public JsonElement? ExternalPurchaseToken; public JsonElement? UnclaimInfo;
}
public sealed record NotificationData { long? AppAppleId; string? BundleId; string? BundleVersion;
    string? Environment; string? SignedTransactionInfo; string? SignedRenewalInfo; int? Status;
    string? ConsumptionRequestReason; }
public sealed record TransactionInfoResponse(string SignedTransactionInfo);
public sealed record HistoryResponse { long? AppAppleId; string BundleId; string Environment;
    bool HasMore; string Revision; IReadOnlyList<string> SignedTransactions; }
public sealed record StatusResponse { IReadOnlyList<SubscriptionGroupIdentifierItem> Data;
    string Environment; long? AppAppleId; string BundleId; }
public sealed record SubscriptionGroupIdentifierItem(string SubscriptionGroupIdentifier,
    IReadOnlyList<LastTransactionsItem> LastTransactions);
public sealed record LastTransactionsItem(int Status, string OriginalTransactionId,
    string SignedTransactionInfo, string SignedRenewalInfo);
public sealed record SendTestNotificationResponse(string TestNotificationToken);
public sealed record TransactionHistoryRequest { string? Revision; DateTimeOffset? StartDate;
    DateTimeOffset? EndDate; IReadOnlyList<string>? ProductIds; bool? Revoked; string? Sort; }
// (Field lists above are shorthand; the code uses `{ get; init; }` properties with XML docs.)

// Layer 2: verification
public sealed class SignedDataVerifier
{
    public SignedDataVerifier(IOptions<AppStoreOptions> options, TimeProvider timeProvider,
        ILogger<SignedDataVerifier> logger);
    public Task<JwsTransaction> VerifyTransactionAsync(string signedTransaction, CancellationToken ct = default);
    public Task<JwsRenewalInfo> VerifyRenewalInfoAsync(string signedRenewalInfo, CancellationToken ct = default);
    public Task<NotificationPayload> VerifyNotificationAsync(string signedPayload, CancellationToken ct = default);
}

// Layer 3: App Store Server API (typed HttpClient)
public sealed class AppStoreServerApiClient
{
    public AppStoreServerApiClient(HttpClient httpClient, IOptions<AppStoreOptions> options,
        TimeProvider timeProvider, ILogger<AppStoreServerApiClient> logger);
    public Task<TransactionInfoResponse> GetTransactionInfoAsync(StoreEnvironment environment,
        string transactionId, CancellationToken ct = default);
    public Task<HistoryResponse> GetTransactionHistoryAsync(StoreEnvironment environment,
        string transactionId, TransactionHistoryRequest? request = null, CancellationToken ct = default);
    public Task<StatusResponse> GetAllSubscriptionStatusesAsync(StoreEnvironment environment,
        string transactionId, CancellationToken ct = default);
    public Task<SendTestNotificationResponse> RequestTestNotificationAsync(StoreEnvironment environment,
        CancellationToken ct = default);
}

// Layer 4: mapping (pure functions, no I/O)
public static class AppStoreMapper
{
    public static SubscriptionSnapshot ToSubscriptionSnapshot(JwsTransaction transaction,
        JwsRenewalInfo? renewalInfo, int? status);
    public static PurchaseSnapshot ToPurchaseSnapshot(JwsTransaction transaction);
    public static NotificationKind ToNotificationKind(string notificationType, string? subtype);
    public static StoreEnvironment? ToEnvironment(string? environment);
}

// Layer 5: facades
public sealed class AppStoreVerifier : IStoreVerifier
{
    public AppStoreVerifier(SignedDataVerifier verifier, AppStoreServerApiClient client,
        IOptions<AppStoreOptions> options, ILogger<AppStoreVerifier> logger);
    public Store Store => Store.AppStore;
    // VerifySubscriptionAsync, VerifyPurchaseAsync, AcknowledgeAsync (completed task)
}

public interface IAppStoreNotificationParser
{
    Task<AppStoreNotification> ParseAsync(string signedPayload, CancellationToken ct = default);
}
public sealed class AppStoreNotificationParser : IAppStoreNotificationParser { /* ctor(SignedDataVerifier, IOptions, ILogger) */ }

public sealed record AppStoreNotification : StoreNotification
{
    public required NotificationPayload Payload { get; init; }
    public JwsTransaction? Transaction { get; init; }
    public JwsRenewalInfo? RenewalInfo { get; init; }
    public SubscriptionSnapshot? Subscription { get; init; }
    public PurchaseSnapshot? Purchase { get; init; }
}

// DI
public static class AppStoreStoreBillingBuilderExtensions
{
    public static StoreBillingBuilder AddAppStore(this StoreBillingBuilder builder,
        Action<AppStoreOptions> configure, Action<IHttpClientBuilder>? configureHttpClient = null);
}
```

DI types (decided, Q1: they live in the core package; ADR-0003 is amended in PR-A to allow
`Microsoft.Extensions.DependencyInjection.Abstractions` there, and only that package):

```csharp
public static class StoreBillingServiceCollectionExtensions
{
    public static StoreBillingBuilder AddStoreBilling(this IServiceCollection services);
}
public sealed class StoreBillingBuilder { public IServiceCollection Services { get; } }
```

`AddStoreBilling()` registers `TimeProvider.System` (`TryAddSingleton`) and
`ISubscriptionVerifier` → `CompositeSubscriptionVerifier`. `AddAppStore` registers the options
with validation and `ValidateOnStart`, `SignedDataVerifier` (singleton), the typed client
`AppStoreServerApiClient`, `AppStoreVerifier` as `IStoreVerifier` and as a keyed service
`Store.AppStore`, and `IAppStoreNotificationParser`.

Lifetimes: `SignedDataVerifier`, `AppStoreTokenGenerator` (holds the imported `ECDsa` key) and
`AppStoreNotificationParser` are singletons. `AppStoreServerApiClient` is a typed client from
`AddHttpClient` (transient; the factory pools the handlers). `AppStoreVerifier` is registered as
transient, so it does not keep one `HttpClient` forever; it holds no state of its own. The
`ECDsa` key never lives in the typed client. The composite is transient and takes the
`IStoreVerifier` list. A test resolves the verifier twice and checks that the clients differ and
the token generator is the same instance.

### 4.3 NotificationKind (store-neutral)

Proposed members (Google members are added in #3; additive change):

`Unknown`, `Test`, `SubscriptionPurchased`, `SubscriptionRenewed`, `SubscriptionRecovered`,
`SubscriptionRenewalDisabled`, `SubscriptionRenewalEnabled`, `SubscriptionPlanChanged`,
`SubscriptionRenewalFailed`, `SubscriptionInGracePeriod`, `SubscriptionGracePeriodExpired`,
`SubscriptionExpired`, `SubscriptionRevoked`, `SubscriptionPriceChange`,
`SubscriptionRenewalExtended`, `SubscriptionOfferRedeemed`, `PurchaseCompleted`, `Refunded`,
`RefundDeclined`, `RefundReversed`, `ConsumptionRequest`, `MetadataUpdate`, `Migration`,
`ConsentRevoked`, `ExternalPurchaseToken`, `SeatsChanged`.

Apple mapping (type → kind; a subtype refines it):

| Apple type (subtype) | Kind |
|---|---|
| `SUBSCRIBED` (`INITIAL_BUY`, `RESUBSCRIBE`) | `SubscriptionPurchased` |
| `DID_RENEW` | `SubscriptionRenewed`; (`BILLING_RECOVERY`) → `SubscriptionRecovered` |
| `DID_CHANGE_RENEWAL_STATUS` (`AUTO_RENEW_DISABLED` / `AUTO_RENEW_ENABLED`) | `SubscriptionRenewalDisabled` / `SubscriptionRenewalEnabled` |
| `DID_CHANGE_RENEWAL_PREF` (`UPGRADE`, `DOWNGRADE`, none) | `SubscriptionPlanChanged` |
| `DID_FAIL_TO_RENEW` | `SubscriptionRenewalFailed`; (`GRACE_PERIOD`) → `SubscriptionInGracePeriod` |
| `GRACE_PERIOD_EXPIRED` | `SubscriptionGracePeriodExpired` |
| `EXPIRED` (any subtype) | `SubscriptionExpired` |
| `REVOKE` | `SubscriptionRevoked` |
| `PRICE_INCREASE`, `PRICE_CHANGE` | `SubscriptionPriceChange` |
| `RENEWAL_EXTENDED`, `RENEWAL_EXTENSION` | `SubscriptionRenewalExtended` |
| `OFFER_REDEEMED` | `SubscriptionOfferRedeemed` |
| `ONE_TIME_CHARGE` | `PurchaseCompleted` |
| `REFUND` / `REFUND_DECLINED` / `REFUND_REVERSED` | `Refunded` / `RefundDeclined` / `RefundReversed` |
| `CONSUMPTION_REQUEST`, `METADATA_UPDATE`, `MIGRATION`, `RESCIND_CONSENT`, `EXTERNAL_PURCHASE_TOKEN`, `UNCLAIM_SEATS` | `ConsumptionRequest`, `MetadataUpdate`, `Migration`, `ConsentRevoked`, `ExternalPurchaseToken`, `SeatsChanged` |
| `TEST` | `Test` |
| any other value | `Unknown` (raw strings kept) |

A table-driven test covers every documented type and subtype.

## 5. Behavior

### 5.1 SignedDataVerifier

Order of checks (a failure throws `SignatureVerificationException` with the `VerificationFailure`
in brackets):

1. Split the compact JWS into three base64url parts; decode the header and the payload with the
   source-generated context [`MalformedData`]. Maximum input length 64 KiB (guard against large
   input).
2. Header `alg` must be `ES256` [`UnsupportedAlgorithm`]. `x5c` must have exactly 3 entries
   (standard base64 DER) [`InvalidCertificateChain`].
3. Read `environment` from the payload. A notification has the environment in whichever of `data`,
   `summary`, `appData`, `externalPurchaseToken` or `unclaimInfo` is present (field names
   confirmed in PR-B); a transaction has it in the payload. `Xcode` and
   `LocalTesting` → [`EnvironmentNotAccepted`] before chain work, with a clear message
   ("StoreKit testing data is not signed by Apple"). Unknown values → [`EnvironmentNotAccepted`].
4. Chain: `X509ChainPolicy` with `TrustMode = CustomRootTrust`, `CustomTrustStore` = configured
   roots (default: embedded G3), `ExtraStore` = `x5c[1]`, and `DisableCertificateDownloads = true`
   in both modes (no AIA fetch; revocation is controlled only by `RevocationMode`; confirm on the
   three OSes, risk row 1). `x5c[2]` is not trusted; only the configured roots are. After
   `Build`, require `ChainElements.Count == 3`, element 0 equal to the leaf, element 1 equal to
   `x5c[1]`, and element 2 equal to one of the configured roots [`InvalidCertificateChain`]. Then
   run the OID checks on these elements: leaf extension `1.2.840.113635.100.6.11.1`,
   intermediate extension `1.2.840.113635.100.6.2.1` [`InvalidCertificateChain`].
5. Chain validation time (architecture, Security):
   - `EnableOnlineChecks = false`: `VerificationTime` = payload `signedDate`,
     `VerificationTimeIgnored = false`, `RevocationMode = NoCheck`. As in Apple's libraries.
     The signed date is read from the payload before the signature check; the signature check
     in step 6 then proves it. A missing `signedDate` → [`MalformedData`].
   - `EnableOnlineChecks = true`: `VerificationTime` = `TimeProvider.GetUtcNow()`,
     `RevocationMode = Online`, `RevocationFlag = ExcludeRoot`,
     `UrlRetrievalTimeout = OnlineCheckTimeout`. Status `RevocationStatusUnknown` or
     `OfflineRevocation` → `StoreApiException(Store.AppStore, isTransient: true)` (fail closed).
     `Revoked` → [`InvalidCertificateChain`]. A successful result is cached in memory for
     15 minutes, keyed by the SHA-256 of leaf + intermediate (bounded, at most 32 entries).
6. Signature: `ECDsa` public key from the leaf; must be P-256; signature must be 64 bytes
   (IEEE P1363 `r||s`); `VerifyData(header.payload, signature, SHA256)` [`InvalidSignature`].
7. App identity: read `bundleId`, `appAppleId` and `environment` from the payload (for a
   notification, from whichever block is present, see step 3). `bundleId` must be present and
   equal `BundleId`. Notification blocks only: for `Production`, `appAppleId` must be present
   and equal `AppAppleId` [`AppIdentityMismatch`]. Signed transactions carry no `appAppleId`, so
   a transaction checks `bundleId` and `environment` only. A payload with no bundle ID in any block is rejected with
   `AppIdentityMismatch` (fail closed). `VerifyRenewalInfoAsync` has no bundle ID (the payload
   has none): it checks `environment` only (and the chain and signature). Whoever pairs a
   renewal info with a transaction (parser, facade 5.3) requires equal `originalTransactionId`
   and equal `environment`, else `AppIdentityMismatch`.
8. Environment must be in `AcceptedEnvironments` [`EnvironmentNotAccepted`].

Notification payloads: the outer JWS is checked with steps 1–8. The nested
`signedTransactionInfo` and `signedRenewalInfo` are verified by the parser with the same
verifier. A nested transaction's `bundleId` and `environment` must equal the outer values. A
nested renewal info's `environment` must equal the outer value, and its `originalTransactionId`
must equal the transaction's (no bundle ID check; the payload has none). A payload without
`data` (`summary`, `appData`, `externalPurchaseToken`, `unclaimInfo`) is bound to the app through
the IDs in its own block. No ID in any block → `AppIdentityMismatch`. Such a payload returns
`Kind` and no snapshot.

### 5.2 AppStoreServerApiClient

- Absolute URIs from `ProductionBaseUrl` / `SandboxBaseUrl` (no `BaseAddress`), path segments
  escaped with `Uri.EscapeDataString`.
- A new ES256 JWT for each request, as Apple says (`iat` = now, `exp` = now + 5 minutes). The
  ECDsa key is imported once from `PrivateKeyPem` (`ECDsa.ImportFromPem`) and kept in the
  singleton `AppStoreTokenGenerator`. The `kid`, `iss`, `bid` come from the options. The key
  must be P-256, else `StoreConfigurationException` at start. No Apple token is cached (decided,
  Q2). PR-A clarifies ADR-0001: it allows a token cache but does not require one, and the App
  Store adapter makes a new JWT for each request, as Apple says.
- API credentials (`IssuerId`, `KeyId`, `PrivateKeyPem`) are optional as a group. The options
  validator fails when only some are set. When none are set, any API call (client or facade)
  throws `StoreConfigurationException`; the notification parser needs no credentials.
- Default `HttpClient.Timeout` = 30 s; the host changes it or adds a resilience handler through
  `configureHttpClient`. The library adds no retry of its own.
- Error mapping (`StoreApiException`, `Store.AppStore`):

  | Result | `IsTransient` | Notes |
  |---|---|---|
  | 2xx | — | deserialize with the source-generated context |
  | 400, 401, 403, 404 | false | `ErrorCode` from the body when present; 404 + `4040010` is "not found" |
  | 404 with `4040002` or `4040004` | true | Apple asks for a retry; never a "not found" and never a Sandbox fallback |
  | 429 | true | `RetryAfter` from `Retry-After` |
  | 5xx | true | |
  | `HttpRequestException`, timeout (`TaskCanceledException` without caller cancellation) | true | inner exception kept |
  | invalid JSON in a 2xx body | false | |

- Caller cancellation propagates as `OperationCanceledException`.
- Logs: event ID, endpoint name, environment, status code, duration. No transaction ID in
  `Information` level logs; no JWT, no body.

### 5.3 AppStoreVerifier

- `proof.Store` must be `Store.AppStore`, else `StoreConfigurationException`.
- `proof.Token` is a JWS when it has two `.` characters; else it is a transaction ID.
- JWS: verify with `SignedDataVerifier`, take `environment` and the transaction ID from it, call
  the API in that environment only.
- Transaction ID: call Production; on 404 with `4040010` only, call Sandbox when Sandbox is
  accepted. Any other error, including `4040002` / `4040004` (transient), does not trigger the
  fallback. Only Sandbox accepted → call Sandbox only.
- `VerifySubscriptionAsync`: first get the `originalTransactionId`. A JWS proof has it after
  verification. A plain transaction ID may be any transaction of the subscription (for example a
  renewal), so call Get Transaction Info, verify the result, and take `originalTransactionId`
  from it. Then Get All Subscription Statuses → find the `lastTransactions` item with that
  `originalTransactionId` → verify both signed values → check the pair (equal
  `originalTransactionId` and `environment`, 5.1 step 7) → `AppStoreMapper`. No item →
  `StoreApiException` (not transient, `StatusCode = 404`). No product check: the host grants from
  the snapshot (decided, Q4); the XML docs and README say so.
- `VerifyPurchaseAsync`: Get Transaction Info → verify → accept only `type == "Non-Consumable"`;
  any other type (`Auto-Renewable Subscription`, `Consumable`, `Non-Renewing Subscription`, or
  unknown) throws `SignatureVerificationException(ProductMismatch)` (consumables and non-renewing
  subscriptions are out of scope). The transaction `productId` must equal `proof.ProductId`, else
  `ProductMismatch` (decided, Q4). Then `ToPurchaseSnapshot`.
- `AcknowledgeAsync`: returns a completed task (App Store has no acknowledgement).

### 5.4 Mapping rules

- `status` 1 → `Active`, 2 → `Expired`, 3 → `OnHold`, 4 → `GracePeriod`. Status 5: use
  `revocationType` first (`REFUND_FULL` / `REFUND_PRORATED` → `Refunded`, `FAMILY_REVOKE` →
  `Revoked`). Only when `revocationType` is missing, fall back to: `Refunded` when the
  transaction has `revocationDate` and `revocationReason` is set and the ownership is
  `PURCHASED`; otherwise `Revoked`. No status → `Unknown`.
- `AutoRenews` = `autoRenewStatus == 1`; `RenewalProductId` = `autoRenewProductId`.
- Dates from milliseconds; `Price` = `price / 1000m`.
- `offerType`, `inAppOwnershipType`, `revocationReason` → core enums; unknown → `Unknown`.
- Purchase: with `revocationDate` set, `State` = `Canceled` when `revocationType` is
  `FAMILY_REVOKE`, else `Refunded`; without it, `Purchased`. One `LineItem` (`productId`,
  `quantity`).

## 6. Files

### PR-A: core types and public API tracking

```text
Directory.Build.props                       + PublicApiAnalyzers (non-test projects, PrivateAssets=all),
                                             + IsAotCompatible for StoreBilling and StoreBilling.AppStore
src/StoreBilling/PublicAPI.Shipped.txt      (#nullable enable, empty)
src/StoreBilling/PublicAPI.Unshipped.txt
src/StoreBilling/StoreEnvironments.cs
src/StoreBilling/PurchaseProof.cs
src/StoreBilling/ISubscriptionVerifier.cs
src/StoreBilling/IStoreVerifier.cs
src/StoreBilling/CompositeSubscriptionVerifier.cs
src/StoreBilling/PurchaseSnapshot.cs, LineItem.cs, PurchaseState.cs
src/StoreBilling/Ownership.cs, OfferType.cs, RevocationReason.cs
src/StoreBilling/SubscriptionSnapshot.cs    (new optional fields)
src/StoreBilling/StoreNotification.cs, NotificationKind.cs
src/StoreBilling/Exceptions/StoreBillingException.cs, SignatureVerificationException.cs,
                            VerificationFailure.cs, StoreApiException.cs, StoreConfigurationException.cs
src/StoreBilling.AppStore/PublicAPI.*.txt, src/StoreBilling.GooglePlay/PublicAPI.*.txt (empty)
tests/StoreBilling.Tests/...                (snapshot, composite, flags, ToString redaction, exceptions)
src/StoreBilling/StoreBilling.csproj        + Microsoft.Extensions.DependencyInjection.Abstractions
                                             (8.0.x line; the only package the core may reference)
docs/adr/0003-*.md                          amendment: the core may reference that package only
docs/adr/0001-*.md                          clarification: a token cache is allowed, not required;
                                             the App Store adapter makes a new JWT per request
CHANGELOG.md
```

### PR-B: raw models and SignedDataVerifier

```text
src/StoreBilling.AppStore/StoreBilling.AppStore.csproj   + Microsoft.Extensions.Options,
                                                           .Logging.Abstractions; EmbeddedResource
src/StoreBilling.AppStore/Certificates/AppleRootCA-G3.cer
src/StoreBilling.AppStore/AppStoreOptions.cs
src/StoreBilling.AppStore/Models/JwsTransaction.cs, JwsRenewalInfo.cs, NotificationPayload.cs,
                                 NotificationData.cs
src/StoreBilling.AppStore/Serialization/AppStoreJsonContext.cs (internal)
src/StoreBilling.AppStore/Verification/SignedDataVerifier.cs
src/StoreBilling.AppStore/Verification/JwsReader.cs (internal: split, base64url, header)
src/StoreBilling.AppStore/Verification/AppleChainValidator.cs (internal: chain, OIDs, cache)
src/StoreBilling.AppStore/Verification/AppleRootCertificates.cs (internal)
src/StoreBilling.AppStore/Logging/AppStoreLog.cs (internal, LoggerMessage source generator)
tests/StoreBilling.AppStore.Tests/StoreBilling.AppStore.Tests.csproj   (+ StoreBilling.slnx)
tests/StoreBilling.AppStore.Tests/TestPki/TestCertificateAuthority.cs, TestJws.cs
tests/StoreBilling.AppStore.Tests/Verification/*Tests.cs
CHANGELOG.md, README.md (verification sample)
```

### PR-C: API client, mapper, facades, notifications, DI

```text
src/StoreBilling/ (decided, Q1)            StoreBillingBuilder.cs,
                  StoreBillingServiceCollectionExtensions.cs
src/StoreBilling.AppStore/StoreBilling.AppStore.csproj   + Microsoft.Extensions.Http
src/StoreBilling.AppStore/Models/TransactionInfoResponse.cs, HistoryResponse.cs, StatusResponse.cs,
                                 SubscriptionGroupIdentifierItem.cs, LastTransactionsItem.cs,
                                 SendTestNotificationResponse.cs, TransactionHistoryRequest.cs,
                                 ErrorResponse.cs (internal)
src/StoreBilling.AppStore/Api/AppStoreServerApiClient.cs
src/StoreBilling.AppStore/Api/AppStoreTokenGenerator.cs (internal: ES256 JWT)
src/StoreBilling.AppStore/Mapping/AppStoreMapper.cs
src/StoreBilling.AppStore/AppStoreVerifier.cs
src/StoreBilling.AppStore/Notifications/IAppStoreNotificationParser.cs, AppStoreNotificationParser.cs,
                                        AppStoreNotification.cs
src/StoreBilling.AppStore/DependencyInjection/AppStoreStoreBillingBuilderExtensions.cs,
                                              AppStoreOptionsValidator.cs (internal)
tests/StoreBilling.AppStore.Tests/Api/*, Mapping/*, Notifications/*, DependencyInjection/*
tests/StoreBilling.AppStore.Tests/Fakes/FakeHttpMessageHandler.cs
CHANGELOG.md, README.md (end-to-end App Store sample), docs/architecture.md (corrections, see 9)
```

## 7. Test strategy

- Framework: xUnit, as now. No assertion library is added.
- **Test CA.** `TestCertificateAuthority` creates, in memory, at test run time: a P-256 root, an
  intermediate with extension `1.2.840.113635.100.6.2.1`, a leaf with
  `1.2.840.113635.100.6.11.1` (`CertificateRequest` + `X509Extension`). No key or certificate
  file is committed. Variants: wrong OIDs, expired leaf, leaf not yet valid, other root, RSA
  leaf, two-entry `x5c`.
- **Synthetic JWS.** `TestJws.Sign(payloadJson, chain, alg = "ES256")` builds compact JWS with the
  leaf key. Payloads use neutral values (`com.example.app`, `premium_monthly`,
  `1000000000000001`). Tests set `AppStoreOptions.RootCertificates` to the test root.
- **Verifier cases:** valid transaction / renewal / notification; each `VerificationFailure`;
  tampered payload; tampered signature; DER-encoded signature (must fail); `alg` `none` and
  `HS256`; `Xcode` and `LocalTesting`; Sandbox not accepted; bundle ID and `appAppleId`
  mismatch; chain time = `signedDate` (valid at `signedDate`, expired now → accepted when
  offline); online mode with a test chain that has no OCSP URL → transient `StoreApiException`
  (fail closed); embedded root SHA-256 pin.
- **API client:** `FakeHttpMessageHandler` returns recorded-shape JSON (written by hand from the
  reference, synthetic values). Cases: URL and method per endpoint and environment; JWT header
  and claims (decode and verify with the public key of a generated test key); 401, 404 +
  `4040010`, `4040002` and `4040004` (transient), 429 + `Retry-After`, 500, network error,
  timeout, caller cancellation, invalid JSON; no credentials → `StoreConfigurationException`.
- **Facade:** Production → Sandbox fallback on `4040010` only (not on `4040002` / `4040004`); no
  fallback when Sandbox is not accepted; JWS proof calls only its own environment; subscription
  item not found; a proof that is a non-original (renewal) transaction ID finds the item through
  Get Transaction Info; purchase accepts only `Non-Consumable`, one test per `type` value
  (`Auto-Renewable Subscription`, `Consumable`, `Non-Consumable`, `Non-Renewing Subscription`);
  purchase `productId` mismatch → `ProductMismatch`; a Production signed transaction (no
  `appAppleId` in the payload) with matching bundle ID and environment → accepted; a renewal info with another
  `originalTransactionId` or `environment` → `AppIdentityMismatch`.
- **Notifications without `data`:** table test per payload kind (`summary`, `appData`,
  `externalPurchaseToken`, `unclaimInfo`): own-block IDs match → accepted, no snapshot; wrong
  bundle ID → rejected; no bundle ID in any block → `AppIdentityMismatch`; Production without
  `appAppleId` → `AppIdentityMismatch`.
- **Chain pinning:** `x5c[1]` replaced by another intermediate under the same test root →
  rejected; no certificate download in offline mode.
- **Mapper:** table tests for status (including status 5 with each `revocationType` and with none), offer type, ownership, revocation, dates, price, every
  notification type and subtype.
- **DI:** the container builds; `ValidateOnStart` fails for a missing `BundleId`, a bad key, and
  Production without `AppAppleId`, and only some API credentials set; none set builds and the API call throws `StoreConfigurationException`; `ISubscriptionVerifier` is the composite; keyed service; lifetimes (see 4.2).
- **Time.** `FakeTimeProvider` from the package `Microsoft.Extensions.TimeProvider.Testing`
  (namespace `Microsoft.Extensions.Time.Testing`, targets `net8.0` and `net10.0`). This is a new
  **test-only** dependency in `tests/StoreBilling.AppStore.Tests` (and `tests/StoreBilling.Tests`
  if needed). It does not ship in a package, so ADR-0003 does not apply; the PR says so.
- **Apple test vectors.** Not in this slice. If used later: license check and attribution
  (architecture, Testing).
- Coverage: no repository threshold exists yet; target ≥ 90% lines for `Verification/` and
  `Api/`.

## 8. PublicApiAnalyzers adoption (PR-A)

- `Microsoft.CodeAnalysis.PublicApiAnalyzers` (current stable 5.x) in `Directory.Build.props`
  for non-test projects, `PrivateAssets="all"`, so it is not a package dependency of the users.
- `PublicAPI.Shipped.txt` (empty, `#nullable enable`) and `PublicAPI.Unshipped.txt` in every
  `src/` project, as `AdditionalFiles`. One pair per project for both target frameworks; split
  per framework only if the API differs.
- RS0016 / RS0017 fail the build (warnings are errors). Add the current public API of
  `StoreBilling` to `Unshipped.txt`.
- `CONTRIBUTING.md`: one paragraph on how to update the files (code fix "Add to public API").

## 9. Changes to the architecture text (in PR-C, with the code)

1. Layer 5 says `AppStoreVerifier : IStoreVerifier`; the core model has `ISubscriptionVerifier`.
   This plan has both: `IStoreVerifier : ISubscriptionVerifier` adds `Store`, and the composite
   takes `IEnumerable<IStoreVerifier>`.
2. "Each `Add…` returns an `IHttpClientBuilder` hook" conflicts with the chained sample
   `.AddAppStore(...).AddGooglePlay(...)`. This plan returns the builder and takes an optional
   `Action<IHttpClientBuilder>`.
3. `OfferType` adds `Retention`; `Ownership` adds `Assigned` (both now in Apple's reference).
4. Base URLs are options, with the current hosts as defaults.

## 10. Risks

| Risk | Mitigation |
|---|---|
| `X509Chain` behaves differently on Linux (OpenSSL), macOS and Windows, mainly for custom trust and revocation | CI runs on Ubuntu; run the verifier tests once on macOS and Windows before PR-B merges |
| OCSP uses the OS stack, not `IHttpClientFactory`; the host cannot add a handler | `OnlineCheckTimeout` → `UrlRetrievalTimeout`; documented; fail closed |
| Offline mode accepts a chain that was valid at `signedDate`, also after a certificate is revoked | Same as Apple's libraries; documented; hosts that need more turn on online checks |
| `signedDate` is read before the signature check | It only selects the validation time; the signature check proves it; a test covers a forged date |
| Apple adds fields or enum values | Raw models keep raw strings and ints; mapper maps to `Unknown` |
| Apple changes hosts | Base URLs are options |
| Leaf OID and `Xcode` / `LocalTesting` strings are not on the reference pages | Confirm against Apple's open-source libraries in PR-B; mark in code comments |
| `Microsoft.Extensions.Http` 11.x has no `net8.0` target | Reference the 8.0.x line (lowest version for both targets), also for `DependencyInjection.Abstractions`; hosts can upgrade |
| A record `ToString()` leaks a token | `PrintMembers` override + tests |
| Public API grows too fast before 1.0 | PublicApiAnalyzers diff in every PR |

## 11. Decisions on the former open questions

All six are closed by the owner.

- **Q1.** The core may depend on `Microsoft.Extensions.DependencyInjection.Abstractions` only.
  `AddStoreBilling()` lives in the core. PR-A amends ADR-0003 (scope in section 6).
- **Q2.** A new JWT for each request. No Apple token cache. PR-A clarifies ADR-0001.
- **Q3.** API credentials are optional as a group (all three or none). An API call without them
  throws `StoreConfigurationException`.
- **Q4.** One-time purchase: a product mismatch throws `ProductMismatch`. Subscriptions are not
  checked; the docs say to grant access from the snapshot.
- **Q5.** `RevocationReason` stays a store-neutral enum.
- **Q6.** Status 5 uses `revocationType` first; the rule in 5.4 is the fallback.

## 12. Results from PR-B

Checked on 2026-12-03.

**Notification block field names** (Apple reference pages `data`, `summary`, `appData`,
`externalPurchaseToken`, `unclaimInfo`):

| Block | App identity fields | Environment |
|---|---|---|
| `data` | `appAppleId`, `bundleId` | `environment` |
| `summary` | `appAppleId`, `bundleId` | `environment` |
| `appData` | `appAppleId`, `bundleId` | `environment` |
| `unclaimInfo` | `appAppleId`, `bundleId` | `environment` |
| `externalPurchaseToken` | `appAppleId`, `bundleId` (both required) | no field. As in Apple's App Store Server Libraries: an `externalPurchaseId` that starts with `SANDBOX` means Sandbox, else Production |

A payload with more than one block is rejected with `MalformedData` (fail closed; Apple says there
is exactly one).

**`DisableCertificateDownloads`** (.NET runtime source, `ChainPal.*`):

- Linux (OpenSSL) and Windows (`CERT_CHAIN_DISABLE_AIA`): only the AIA issuer download is off.
  CRL and OCSP downloads follow `RevocationMode` only.
- macOS: one switch controls all network use. The network is on when `RevocationMode` is not
  `NoCheck`, also with `DisableCertificateDownloads = true`. So in online mode macOS can fetch an
  AIA issuer. The pin (chain element 1 must equal `x5c[1]`) rejects any other issuer.
- Offline mode (`NoCheck`): no network on all three. A test checks that a leaf with an AIA URL to
  a local listener causes no connection.

The tests ran on macOS locally and on Linux in CI. Windows is not run yet (risk row 1).

**Other confirmations:** leaf OID `1.2.840.113635.100.6.11.1`, intermediate OID
`1.2.840.113635.100.6.2.1`, and the environment values `Xcode` and `LocalTesting` are in Apple's
App Store Server Library (Java). The downloaded Apple Root CA - G3 has the SHA-256 in section 3.

**Small differences from section 4.2:** the raw model fields are nullable (also
`NotificationType`, `NotificationUuid` and `SignedDate`), so a missing field never fails
deserialization; the verifier rejects a missing `signedDate` with `MalformedData`. The
`SignedDataVerifier` constructor throws `StoreConfigurationException` for an empty `BundleId` or a
root certificate that cannot be read.
