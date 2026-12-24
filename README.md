# StoreBilling

Server-side .NET SDK for App Store, Google Play and Stripe subscriptions and purchases.

> Status: 1.1.0. 1.0.0 was the first stable version. The first release was 0.1.0.

## Why

Apple publishes its App Store Server Library for Swift, Java, Python and Node, but not for .NET.
Google publishes a generated .NET client for the Play Developer API, but no store-neutral model.
StoreBilling gives a .NET backend one way to verify purchases and handle store notifications for
both stores, and for web payments through Stripe.

Targets .NET 8 and .NET 10.

## Packages

| Package | Purpose |
|---|---|
| `StoreBilling` | Store-neutral subscription model and abstractions |
| `StoreBilling.AppStore` | Signed data (JWS) verification, App Store Server API, Server Notifications v2 |
| `StoreBilling.GooglePlay` | Google Play Developer API (subscriptions, one-time purchases, acknowledgement, voided purchases), Real-time Developer Notifications |
| `StoreBilling.Stripe` | Stripe subscriptions and one-time payments (web), webhook signature verification, refunds and disputes, event recovery. No Stripe SDK dependency |
| `StoreBilling.Paddle` | Paddle Billing subscriptions and one-time transactions (web), webhook signature verification, refunds and chargebacks, event recovery. No Paddle SDK dependency |
| `StoreBilling.Entitlements` | Optional: a catalog of products, entitlements and features, store and manual grants, access computed at read time. It keeps state only in a store that you select |
| `StoreBilling.Entitlements.EntityFrameworkCore` | The provider-neutral EF Core storage for `StoreBilling.Entitlements` (a model in your own `DbContext`). The package of your database brings it |
| `StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql` | Optional: the EF Core store on PostgreSQL (Npgsql provider) |
| `StoreBilling.Entitlements.EntityFrameworkCore.SqlServer` | Optional: the EF Core store on SQL Server 2019+ and Azure SQL Database |
| `StoreBilling.Entitlements.EntityFrameworkCore.Sqlite` | Optional: the EF Core store on SQLite |

## Install

Install the package of each store you use. Each one brings `StoreBilling`.

```bash
dotnet add package StoreBilling.AppStore --version 1.1.0
dotnet add package StoreBilling.GooglePlay --version 1.1.0
dotnet add package StoreBilling.Stripe --version 1.1.0
```

Add the optional entitlements layer when you want access rules and grants:

```bash
dotnet add package StoreBilling.Entitlements --version 1.1.0
dotnet add package StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql # or .SqlServer, .Sqlite
```

Install `StoreBilling` alone only for the model and the abstractions.

## Scope

- Verify signed transactions, renewal info and notifications from the App Store.
- Read and acknowledge Google Play subscriptions and one-time purchases; verify and parse
  Real-time Developer Notifications.
- Read Stripe subscriptions and one-time payments (Checkout or PaymentIntents); verify webhook
  signatures; read refunds and disputes. The library only reads: your code creates the Checkout
  sessions.
- Read Paddle Billing subscriptions and one-time transactions; verify webhook signatures; read refunds
  and chargebacks. The library only reads: your code creates the transactions and checkouts.
- Map every store to one `SubscriptionSnapshot` with a `SubscriptionStatus`.
- Dependency-injection extensions for ASP.NET Core hosts.
- Optional: `StoreBilling.Entitlements` maps products to entitlements and features and answers
  "does this user have this feature now?". The other packages stay stateless.

## Verify App Store signed data

```csharp
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StoreBilling.AppStore;

var options = Options.Create(new AppStoreOptions
{
    BundleId = "com.example.app",
    AppAppleId = 1234567890, // required for Production notifications
});
var verifier = new SignedDataVerifier(options, TimeProvider.System, NullLogger<SignedDataVerifier>.Instance);

// Throws SignatureVerificationException when a check fails.
JwsTransaction transaction = await verifier.VerifyTransactionAsync(signedTransaction);
NotificationPayload notification = await verifier.VerifyNotificationAsync(signedPayload);
```

The verifier trusts only Apple Root CA - G3, embedded from
<https://www.apple.com/certificateauthority/AppleRootCA-G3.cer>
(SHA-256 `63343ABFB89A6A03EBB57E9B3F5FA7BE7C4F5C756F3017B3A8C488C3653E9179`). Use
`AppStoreOptions.RootCertificates` to replace it. By default the certificate chain is validated at
the `signedDate` of the payload, as Apple's own libraries do; set `EnableOnlineChecks` to validate
at the current time with an online revocation check.

## App Store quick start

```csharp
using StoreBilling;
using StoreBilling.AppStore;

builder.Services.AddStoreBilling()
    .AddAppStore(o =>
    {
        o.BundleId = "com.example.app";
        o.AppAppleId = 1234567890;                          // required when Production is accepted
        o.IssuerId = builder.Configuration["AppStore:IssuerId"]!;   // API credentials: all three or none
        o.KeyId = builder.Configuration["AppStore:KeyId"]!;
        o.PrivateKeyPem = builder.Configuration["AppStore:PrivateKey"]!; // the .p8 file (P-256)
    });

// Verify a proof from the app (a signed transaction or a transaction ID).
app.MapPost("/purchases/app-store", async (ISubscriptionVerifier verifier, PurchaseRequest request) =>
{
    var snapshot = await verifier.VerifySubscriptionAsync(
        new PurchaseProof(Store.AppStore, request.ProductId, request.Token));

    // Grant access from snapshot.ProductIds, never from request.ProductId (the client sends it).
    // Compare snapshot.AccountToken with the current user.
    return snapshot.GrantsAccess(TimeProvider.System.GetUtcNow()) ? Results.Ok() : Results.Forbid();
});

// App Store Server Notifications V2. No API credentials are needed for this.
app.MapPost("/notifications/app-store", async (IAppStoreNotificationParser parser, SignedBody body) =>
{
    AppStoreNotification notification = await parser.ParseAsync(body.SignedPayload);
    // Deduplicate on notification.NotificationId; use notification.Kind and notification.Subscription.
    return Results.Ok();
});
```

- Options are validated on start. Only some of the three API credentials set is an error.
- A signed transaction makes the library call the API in its own environment. A transaction ID
  calls Production, then Sandbox when Production does not know the transaction.
- `VerifyPurchaseAsync` accepts only non-consumable products and checks the product ID.
- `StoreApiException.IsTransient` tells which API failures a retry can fix. The library does not
  retry; add a resilience handler with the `configureHttpClient` argument of `AddAppStore`. The
  default timeout is 30 seconds.

## Google Play quick start

```csharp
using StoreBilling;
using StoreBilling.GooglePlay;

builder.Services.AddStoreBilling()
    .AddGooglePlay(o =>
    {
        o.PackageName = "com.example.app";
        // The JSON key of a service account that has access to the app in Play Console.
        o.ServiceAccountJson = builder.Configuration["GooglePlay:ServiceAccount"]!;
        // Pub/Sub push: the audience and the service account of the push subscription.
        o.PushAudience = "https://example.com/notifications/google-play";
        o.PushServiceAccountEmail = "pubsub-push@example.iam.gserviceaccount.com";
    });

// Verify a purchase token from the app, grant access, then acknowledge.
app.MapPost("/purchases/google-play", async (ISubscriptionVerifier verifier, PurchaseRequest request) =>
{
    var proof = new PurchaseProof(Store.GooglePlay, request.ProductId, request.Token);
    var snapshot = await verifier.VerifySubscriptionAsync(proof);
    if (!snapshot.GrantsAccess(TimeProvider.System.GetUtcNow()))
    {
        return Results.Forbid();
    }

    // Grant access from snapshot.ProductIds and compare snapshot.AccountToken with the current user.
    // Then acknowledge: Google refunds a purchase that is not acknowledged within three days.
    await verifier.AcknowledgeAsync(proof);
    return Results.Ok();
});

// Real-time Developer Notifications through a Pub/Sub push subscription.
app.MapPost("/notifications/google-play", async (HttpRequest http, IGooglePlayNotificationParser parser) =>
{
    using var body = new MemoryStream();
    await http.Body.CopyToAsync(body);
    GooglePlayNotification notification = await parser.ParsePushAsync(body.ToArray(), http.Headers.Authorization);
    // Deduplicate on notification.NotificationId; use notification.Kind and notification.Subscription
    // or notification.Purchase (the current state from the API).
    return Results.Ok();
});
```

- Options are validated on start. `ServiceAccountJson` is required while `ResolveState` is
  `true` (default). Set `PushAudience` and `PushServiceAccountEmail` together, or neither when you
  use a pull subscription (`ParseMessageAsync`).
- The push token (OIDC, RS256) is verified before the body is read: Google signing keys, issuer,
  audience, time, email and `email_verified`.
- `VerifySubscriptionAsync` does not check the product ID of the proof. `VerifyPurchaseAsync` reads
  a one-time purchase and requires the product ID of the proof.
- A test purchase is `StoreEnvironment.Sandbox`. Set `AcceptedEnvironments` to reject it.
- `AcknowledgeAsync` reads the purchase first, so a second call does nothing. The proof does not
  say if the token is a subscription or a one-time purchase, so it reads it as a subscription
  first. When you know the kind, resolve `GooglePlayVerifier` and call
  `AcknowledgeSubscriptionAsync` or `AcknowledgePurchaseAsync` (one request fewer). A pending
  purchase throws `InvalidOperationException`.
- A revoked or refunded subscription has the Google state `EXPIRED`. Only the notification parser
  reports `Revoked` (RTDN 12) and `Refunded` (voided full refund), and only when the fresh state is
  `EXPIRED`: a refund of one renewal order without a revoke keeps a live subscription live.
  `VerifySubscriptionAsync` returns `Expired`.
- The library does not retry. `StoreApiException.IsTransient` tells which failures a retry can
  fix. A transient error in the parser means: answer with a non-2xx status, so Pub/Sub sends the
  message again. The default timeout is 30 seconds; use the `configureHttpClient` argument of
  `AddGooglePlay` to change it or to add a resilience handler.
- Not AOT-compatible: `Google.Apis.Auth` brings `Newtonsoft.Json`. A host that publishes with AOT
  gets trim warnings from Google's packages.

## Both stores

```csharp
builder.Services.AddStoreBilling()
    .AddAppStore(o => { /* as above */ })
    .AddGooglePlay(o => { /* as above */ });

// One endpoint for both stores: the composite sends each proof to the verifier of its store.
app.MapPost("/purchases", async (ISubscriptionVerifier verifier, PurchaseRequest request) =>
{
    var proof = new PurchaseProof(request.Store, request.ProductId, request.Token);
    var snapshot = await verifier.VerifySubscriptionAsync(proof);
    if (!snapshot.GrantsAccess(TimeProvider.System.GetUtcNow()))
    {
        return Results.Forbid();
    }

    // Store the entitlement first, then acknowledge. AcknowledgeAsync does nothing for the App Store.
    await verifier.AcknowledgeAsync(proof);
    return Results.Ok(new { snapshot.Status, snapshot.ExpiresAt, snapshot.ProductIds });
});
```

## Stripe quick start (web payments)

```csharp
using StoreBilling;
using StoreBilling.Stripe;

builder.Services.AddStoreBilling()
    .AddStripe(o =>
    {
        // A restricted key with read access is enough: the library sends only GET requests.
        o.SecretKey = builder.Configuration["Stripe:RestrictedKey"]!;
        o.WebhookSecrets.Add(builder.Configuration["Stripe:WebhookSecret"]!);
    });

// The web client sends the Checkout Session ID from the success URL ({CHECKOUT_SESSION_ID}).
app.MapPost("/purchases/stripe", async (StripeVerifier verifier, string sessionId) =>
{
    var snapshot = await verifier.VerifySubscriptionAsync(new PurchaseProof(Store.Stripe, "", sessionId));
    // Grant access from snapshot.LineItems; compare snapshot.AccountToken with the current user.
    return snapshot.GrantsAccess(TimeProvider.System.GetUtcNow()) ? Results.Ok() : Results.Forbid();
});

// The webhook endpoint makes no Stripe API call: verify, store the event ID, answer 2xx.
app.MapPost("/notifications/stripe", async (HttpRequest http, IStripeNotificationParser parser, IInbox inbox) =>
{
    using var body = new MemoryStream();
    await http.Body.CopyToAsync(body); // the raw bytes, before any JSON binding
    StripeNotification notification = parser.Parse(body.ToArray(), http.Headers["Stripe-Signature"]);
    await inbox.AddIfNewAsync(notification.NotificationId); // your durable inbox
    return Results.Ok();
});

// The worker reads the event and the current state from the API.
StripeNotification resolved = await parser.GetEventAsync(eventId);
// resolved.Subscription or resolved.Purchase is the fresh state (null for types without a state).
```

- The account token is the metadata value `account_token` (`AccountTokenMetadataKey`) of the
  subscription or the PaymentIntent, else the `client_reference_id` of the Checkout Session. Set
  the metadata when you create the session; the metadata wins over a different reference.
- `past_due` is `GracePeriod` while Stripe has a retry planned, else `OnHold`. A refund of one
  invoice does not end a live subscription: cancel the subscription in Stripe to end access.
- The library pins `Stripe-Version` (`StripeApiVersion.Default`), so the account default API version
  does not change what it reads.
- See the [host integration guide](docs/guides/host-integration.md#web-purchases-with-stripe) for the
  event list, the key permissions and the store rules on links to web payments.

## Paddle quick start (web payments)

`StoreBilling.Paddle` is new and not released yet; the version number follows with its first release.

```csharp
using StoreBilling;
using StoreBilling.Paddle;

builder.Services.AddStoreBilling()
    .AddPaddle(o =>
    {
        o.Environment = StoreEnvironment.Sandbox; // or Production: one registration, one environment
        // A read-only key is enough: the library sends only GET requests.
        o.ApiKey = builder.Configuration["Paddle:ApiKey"]!;                   // pdl_sdbx_apikey_… or pdl_live_apikey_…
        o.WebhookSecrets.Add(builder.Configuration["Paddle:WebhookSecret"]!); // pdl_ntfset_… of the destination
    });

// The web client sends the subscription ID (sub_…) or the transaction ID (txn_…) that Paddle.js returns.
app.MapPost("/purchases/paddle", async (PaddleVerifier verifier, ICurrentUser user, string subscriptionOrTransactionId) =>
{
    var snapshot = await verifier.VerifySubscriptionAsync(new PurchaseProof(Store.Paddle, "", subscriptionOrTransactionId));

    // Paddle IDs are not secrets (they are in checkout URLs, receipts and support mail), so the ID alone proves
    // nothing: bind the purchase to the signed-in user. A missing token gives no grant.
    if (snapshot.AccountToken is null || !string.Equals(snapshot.AccountToken, user.AccountToken, StringComparison.Ordinal))
    {
        return Results.Forbid();
    }

    // Grant access from snapshot.LineItems, never from the product ID in the request.
    return snapshot.GrantsAccess(TimeProvider.System.GetUtcNow()) ? Results.Ok() : Results.Forbid();
});

// The webhook endpoint makes no Paddle API call: verify, store the event ID, answer 2xx within 5 seconds.
app.MapPost("/notifications/paddle", async (HttpRequest http, IPaddleNotificationParser parser, IInbox inbox) =>
{
    using var body = new MemoryStream();
    await http.Body.CopyToAsync(body); // the raw bytes, before any JSON binding or white space change
    PaddleNotification notification = parser.Parse(body.ToArray(), http.Headers["Paddle-Signature"]);
    await inbox.AddIfNewAsync(notification.NotificationId); // your durable inbox: Paddle can send an event twice
    return Results.Ok();
});

// The worker reads the event and the current state from the API.
PaddleNotification? resolved = await parser.GetEventAsync(eventId);
if (resolved is null)
{
    // The event is not in the stream (older than the 90 days that Paddle keeps, or not of this account):
    // permanent. Dead-letter the inbox item; do not retry.
}
// resolved.Subscription or resolved.Purchase is the fresh state; both are null for an entity that is gone
// or has no state. A StoreApiException (429, 5xx, network) is transient: retry the item.
```

- The signature is HMAC-SHA256 over `{ts}:{raw body}`. The default window for `ts` is 5 seconds
  (`WebhookTolerance`, at most 1 hour): keep the server clock on NTP. A bad signature throws
  `SignatureVerificationException`: answer 400, log the `Failure`, and fix the secret or the clock.
  Paddle retries every non-2xx answer (live: up to 60 attempts over about two days), so a skewed clock
  recovers once it is fixed.
- Paddle does not guarantee the order of events and can send one twice. Compare `SentAt` (when the
  event happened) and read the current state before you change access. For a refund, dedupe by
  `EntityId` (the adjustment ID) plus `Kind`, not by the event ID alone: `adjustment.created` and
  `adjustment.updated` can both carry `approved`.
- `past_due` is `OnHold` (no access): Paddle has no grace period, and your code decides any grace
  policy. This differs from Stripe: a Stripe `past_due` with a retry planned is `GracePeriod` (access until
  the next attempt), but a Paddle `past_due` cuts access at the first failed payment, although Paddle also
  retries. `GracePeriodEndsAt` is always `null`, so a host that wants a grace period adds it itself. A paused
  subscription is `Paused`. A canceled subscription is `Expired`, or `Refunded` or `Revoked` when its last
  completed transaction has an approved full refund or chargeback. A refund of a live subscription does not
  end it: cancel the subscription in Paddle to end access.
- For `Expired`, `Refunded` and `Revoked`, `ExpiresAt` is `canceled_at` (when the cancel was used), not the
  end of paid access: a scheduled cancel can end later. Do not use it to compute paid-through time. An
  `active` subscription that has no end time at all is `Unknown`, never unlimited access.
- `subscription.updated` is always `SubscriptionUpdated`; `ScheduledChangeAction` shows a pending
  cancel, pause or resume (it repeats while pending). `subscription.activated` also fires when a trial
  ends: it is `SubscriptionPurchased` for a start and `SubscriptionUpdated` after a trial.
- A pending or partial refund is `Unknown`: read `Status` and `AdjustmentType` to tell them apart. Only
  a full approved refund or chargeback is `Refunded`.
- A Paddle object has no live flag. `Environment` comes from your options, and the API host follows
  it (`api.paddle.com` or `sandbox-api.paddle.com`); a key of the other environment gets 401 or 403.
  Use the secret of the destination that belongs to the same environment.
- Set the account token in `custom_data` (`account_token`, `AccountTokenCustomDataKey`) on the
  server when you create the transaction; Paddle copies it to the subscription. A client can set
  `custom_data` in Paddle.js, so do not trust a value that the browser sent. The token is read from the
  subscription on every entry point. With a `txn_…` proof the transaction is read too, and the token is
  `null` (no grant, a warning in the log) when the transaction has a different token, or when only the
  transaction has one.
- `Price` is the list price of one item (before tax and discounts) in major units; it is `null` for several
  items and for a currency that Paddle does not list. CLP, JPY, KRW and VND have no minor unit.
- Paddle has no read-event-by-ID call. `GetEventAsync` reads the time from the ID (an event ID is a ULID) and
  pages the event stream from five minutes before it until the exact ID; Paddle keeps events for 90 days.
  `ListEventsAsync(since, types)` lists them oldest first for recovery after an outage; put each
  `NotificationId` in the inbox and resolve it in the worker. The client sends GET
  requests only and does not retry: add a resilience handler through the second argument of `AddPaddle`
  (wait for `StoreApiException.RetryAfter` on a 429; Paddle blocks the IP address for 60 seconds).

## Recovering missed notifications

### App Store

Apple keeps a history of the notifications it tried to send: 180 days in Production, 30 days in
Sandbox. After an outage, read the history and process what you missed. Each notification goes
through the same verification and parsing as a pushed one. This needs the API credentials.

```csharp
using StoreBilling;
using StoreBilling.AppStore;

// AppStoreNotificationHistory comes from AddAppStore.
var request = new NotificationHistoryRequest
{
    StartDate = DateTimeOffset.UtcNow.AddDays(-2),
    EndDate = DateTimeOffset.UtcNow,
    OnlyFailures = true, // only notifications that did not reach your server
};

await foreach (AppStoreNotificationHistoryResult result in history.GetAllAsync(StoreEnvironment.Production, request))
{
    if (result.Item is { } item)
    {
        // Store item.SignedPayload in your inbox (as for a pushed notification), or use
        // item.Notification directly. Deduplicate on item.Notification.NotificationId.
    }
    else if (result.Failure is { } failure)
    {
        // Log failure.Reason, failure.PageNumber, failure.Index and failure.SendAttempts.
        // A failure never holds the payload.
    }
}
```

- `GetAllAsync` follows the pagination token until Apple has no more pages. `GetPageAsync` gets
  one page (at most 20 records) with `HasMore` and `PaginationToken`.
- Filters: `NotificationType`, `NotificationSubtype` (needs a type), `TransactionId` (not with a
  type) and `OnlyFailures`. A request that breaks these rules throws `ArgumentException`.
- Apple can list a notification that your server already got, so deduplicate on `NotificationId`.
- A record that fails verification or is not well formed does not stop the call. `GetPageAsync`
  returns the good ones in `Items` (each with its raw `SignedPayload`) and the others in
  `Failures` (reason, index, send attempts; never the payload). `GetAllAsync` yields one result
  for each record: an `Item` or a `Failure`. A transient `StoreApiException` and cancellation
  still throw.
- If Apple says `HasMore` but gives no pagination token, `GetAllAsync` throws
  `StoreApiException`, so a gap is never silent.
- To read the raw records, call `AppStoreServerApiClient.GetNotificationHistoryAsync`. The signed
  payloads are then not verified.

### Google Play

Google keeps no notification history. Pub/Sub sends a message again until the retention time of
the subscription ends, so a short outage loses nothing. To find refunds and chargebacks that you
missed, list the voided purchases (at most 30 days back). This needs the service account key.

```csharp
using StoreBilling.GooglePlay;

// PlayDeveloperApiClient comes from AddGooglePlay.
var request = new VoidedPurchasesRequest
{
    StartTime = DateTimeOffset.UtcNow.AddDays(-2),
    IncludeSubscriptions = true, // default: one-time purchases only
};

do
{
    VoidedPurchasesListResponse page = await client.ListVoidedPurchasesAsync(request);
    foreach (VoidedPurchase voided in page.VoidedPurchases ?? [])
    {
        // Remove access for voided.OrderId / voided.PurchaseToken. Deduplicate on OrderId:
        // subscription renewals share one purchase token.
    }

    request = request with { PageToken = page.TokenPagination?.NextPageToken };
}
while (request.PageToken is not null);
```

- Each item has the purchase token, the order ID, the purchase and voided times (milliseconds
  since the Unix epoch), `VoidedSource` (0 user, 1 developer, 2 Google), `VoidedReason` (for
  example 7 chargeback) and, for a quantity-based partial refund, `VoidedQuantity`
  (`IncludeQuantityBasedPartialRefund`).
- Google does not say if a voided purchase is a subscription or a one-time purchase. Look up the
  token in your own records, or call `GetSubscriptionAsync` and `GetProductPurchaseAsync`.
- The time filter is the time Google saw the purchase as voided. Google ignores the times when a
  page token is set.
- Errors map as for the other endpoints: `StoreApiException` with `IsTransient`.

### Stripe

Stripe retries a webhook for up to three days (live mode) and keeps events for 30 days. After a
longer outage, list the events and put each ID in the inbox; the worker resolves them as usual.

```csharp
// Exact type names: Stripe takes no * wildcard in this filter (up to 20 types).
string[] types = ["customer.subscription.updated", "customer.subscription.deleted", "invoice.paid", "charge.refunded"];
await foreach (StripeNotification notification in parser.ListEventsAsync(DateTimeOffset.UtcNow.AddDays(-7), types))
{
    await inbox.AddIfNewAsync(notification.NotificationId);
}
```

For reconciliation, `StripeVerifier.ListSubscriptionsAsync(new StripeSubscriptionQuery { CreatedAfter = … })`
yields a fresh snapshot for each subscription.

## Entitlements

`StoreBilling.Entitlements` maps store products to
entitlements and features, stores one grant for each purchase, and answers access checks at read
time.

```csharp
services.AddStoreBilling()
    .AddAppStore(...)
    .AddGooglePlay(...)
    .AddEntitlements(e => e
        .AddFeature("offline_maps")
        .AddEntitlement("premium", "offline_maps")
        .MapProduct(Store.AppStore, "premium_monthly", "premium")
        .MapProduct(new ProductRef { Store = Store.GooglePlay, ProductId = "premium", PlanId = "monthly" }, "premium")
        .UseInMemoryStore());

// Purchase endpoint: bind the purchase to the signed-in user.
var result = await entitlements.ApplyAsync(snapshot, EntitlementSubject.User(user.Id), user.AccountToken, ct);

// Notification worker: the subject comes from the stored grant.
await entitlements.RefreshAsync(snapshot, ct);

// Access check, computed at read time.
var allowed = await entitlements.HasFeatureAsync(EntitlementSubject.User(user.Id), "offline_maps");
```

For an admin tool: `RevokeGrantAsync(subject, grantId, revokedBy)` revokes a manual grant only for
its subject, and `IEntitlementAdminQueries` (registered by both shipped stores) lists the products
in the store grants and counts the subjects that a catalog change touches.

`IEntitlementService` also records a subscription event history: one `SubscriptionChain` for each
subscription (start, first offer, free trial, auto-renew off time, end and end reason) and
append-only `SubscriptionEvent` rows (`Started`, `Renewed`, `AutoRenewDisabled`, `Expired`, …). Read
them with `ISubscriptionEventQueries` (registered by the shipped stores). The stores count a return
differently: an App Store return is `Resubscribed` in the same chain, a Google Play or Stripe return
after the end is a new chain (a new subscription). Details:
[host integration guide](docs/guides/host-integration.md#subscription-event-history).

For a dashboard, `ISubscriptionStatisticsQueries` (registered by the shipped stores, `null` for a
host store without it) counts over the grants and the history: active subscriptions by store, and
for an interval or each local day: new subscriptions and trials, returns, auto-renew off and on,
expirations, losses, churn and trial to paid. Production is the default; sandbox is opt-in. A
Google Play return after the end counts as a new subscription and an App Store return as
`Resubscribed`; the guide lists the definitions and limits:
[statistics](docs/guides/host-integration.md#subscription-statistics).

`ApplyAsync` grants only when the account token matches and the purchase is not bound to another
user. A refund, revoke or expiry of a stored grant always lands, also when the token is missing.
The newest snapshot (`ObservedAt`) wins. A Google Play replacement supersedes the old purchase only
after it is paid, and only when the old purchase has the same owner. `UseInMemoryStore()` is for tests and one instance. For production, use an
EF Core store below, or implement `IEntitlementStore`. Rules:
[host integration guide](docs/guides/host-integration.md#with-storebillingentitlements).

### EF Core stores (PostgreSQL, SQL Server, SQLite)

The EF Core store puts five tables into your own `DbContext`. You own the migrations, the schema
and the transaction. Install the package of your database. It brings the provider-neutral core
`StoreBilling.Entitlements.EntityFrameworkCore`, but not the EF Core provider: you add that one
(for example `Npgsql.EntityFrameworkCore.PostgreSQL`). The packages are not AOT-compatible.

| Database | Package | Model method | Registration |
|---|---|---|---|
| PostgreSQL | `StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql` | `ApplyStoreBillingEntitlementsForPostgreSql(schema, tablePrefix)` | `UsePostgreSqlStore<TContext>()` |
| SQL Server 2019+, Azure SQL Database | `StoreBilling.Entitlements.EntityFrameworkCore.SqlServer` | `ApplyStoreBillingEntitlementsForSqlServer(schema, tablePrefix)` | `UseSqlServerStore<TContext>()` |
| SQLite | `StoreBilling.Entitlements.EntityFrameworkCore.Sqlite` | `ApplyStoreBillingEntitlementsForSqlite(tablePrefix)` | `UseSqliteStore<TContext>()` |

```csharp
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyStoreBillingEntitlementsForPostgreSql(schema: "billing");
    }
}

services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));
services.AddStoreBilling()
    .AddEntitlements(e => e
        .AddFeature("offline_maps")
        .AddEntitlement("premium", "offline_maps")
        .MapProduct(Store.AppStore, "premium_monthly", "premium")
        .UsePostgreSqlStore<AppDbContext>(seedCatalogIfEmpty: true));
```

Then add a migration (`dotnet ef migrations add AddEntitlements`). The packages ship none. Install
the same version of all `StoreBilling.Entitlements.EntityFrameworkCore*` packages: a provider
package needs the core of its own version.

- Each write is atomic and runs at once. The store never calls `SaveChanges`, so it does not save
  your tracked changes.
- Each statement joins `Database.CurrentTransaction`. To commit a grant together with your own
  data (for example an audit entry), start the transaction before the call. Without a
  transaction, each write commits alone.
- The tables are read-only for your code: the entity types are internal. Use the stores.
- A store key, a subject type or a subject ID that ends with a space is rejected with an
  `ArgumentException`, on every database (SQL Server ignores trailing spaces when it compares text).
- The in-code catalog is written only to an empty database. Later edits go through
  `IEntitlementCatalogStore.SaveCatalogAsync` with the version that you read. A save inside your
  transaction does not clear the catalog cache: call `EntitlementCatalogCache.Invalidate()` after
  your commit.
- After such an edit, a stored catalog that differs from the in-code catalog logs the Warning event
  6011 (once for each version pair in a process). It is expected when you edit the catalog at run
  time; filter the log category
  `StoreBilling.Entitlements.EntityFrameworkCore.EntityFrameworkEntitlementCatalogStore` to hide it.

The public behavior is the same on the three databases, with these differences:

| Topic | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|
| Key length | no limit | store key 800, subject type 64, subject ID 768 characters; a longer value gives `ArgumentException` (the index key limit is 1700 bytes) | no limit |
| Text comparison | ordinal, case-sensitive | the same, with the collation `Latin1_General_100_BIN2` on every text column | the same (`BINARY`) |
| Parallel writers | row locks | row locks; outside your transaction, the store runs a write again after a deadlock (at most 5 times) | one writer for each database file; other writers wait up to the command timeout, then fail with `SQLITE_BUSY` |
| Your transactions | in parallel | in parallel | one at a time (`BEGIN IMMEDIATE`) |
| Several processes | yes | yes | on a local disk only (not a network share); WAL mode recommended; not for several servers |
| Schema | yes | yes | no |
| Time columns | `timestamptz` | `datetimeoffset(6)` | `INTEGER`: UTC microseconds since 1970-01-01; your own SQL must convert them |
| Minimum version | the versions of the Npgsql provider | SQL Server 2019, Azure SQL Database (compatibility level 130 or higher for `OPENJSON`) | SQLite 3.38 (the library of `Microsoft.EntityFrameworkCore.Sqlite` 8 and 10 is newer) |

All three keep times in UTC with microsecond precision, and read them with offset 0. Two of your
transactions that write the same grants in the opposite order can deadlock on PostgreSQL and on
SQL Server; keep such transactions short, or use a retry strategy around them
(`EnableRetryOnFailure` on SQL Server).

#### Update from 1.0

The event history adds two tables (`subscription_chains`, `subscription_events`) and five nullable
columns on `store_grants` (`chain_id`, `auto_renews`, `offer_type`, `is_free_trial`,
`started_at`).

1. Update all `StoreBilling.Entitlements*` packages to the same version.
2. Run `dotnet ef migrations add AddSubscriptionEvents`. The migration only adds tables, columns
   and indexes; it changes no data.
3. Apply the migration before the first deploy of the new version. The packages ship no
   migrations ([ADR-0007](docs/adr/0007-ef-core-storage-in-host-dbcontext.md)).
4. On SQLite, start a host transaction with `BEGIN IMMEDIATE` (the default of
   `Database.BeginTransaction`).

Grants that are already stored get a legacy chain at their next write (no `Started` event).

#### Update from 0.3 (breaking)

In 1.0.0 the PostgreSQL store moved into its own package. The tables, the columns and the SQL do
not change.

1. Add the package `StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql` (the same version as the core).
2. Change `modelBuilder.ApplyStoreBillingEntitlements(…)` to
   `modelBuilder.ApplyStoreBillingEntitlementsForPostgreSql(…)`. The arguments do not change.
3. Change `UseEntityFrameworkCoreStore<TContext>()` to `UsePostgreSqlStore<TContext>()`.
4. If you make the stores yourself, change `new EntityFrameworkEntitlementStore(context)` to
   `new PostgreSqlEntitlementStore(context)`, and `new EntityFrameworkEntitlementCatalogStore(…)` to
   `new PostgreSqlEntitlementCatalogStore(…)`.
5. Run `dotnet ef migrations add`. The migration is empty.

Decisions: [ADR-0007](docs/adr/0007-ef-core-storage-in-host-dbcontext.md),
[ADR-0009](docs/adr/0009-ef-core-provider-packages.md).

## Guides

- [Host integration guide](docs/guides/host-integration.md): inbox, retries, reconciliation, recovery
  after an outage, access rules, web purchases with Stripe and monitoring.

## Build

```bash
dotnet build StoreBilling.slnx
dotnet test StoreBilling.slnx
```

The PostgreSQL and SQL Server store tests start the database in a container (Testcontainers), so
they need Docker. The SQL Server image `mcr.microsoft.com/mssql/server:2019-latest` is linux/amd64
only. On an arm64 computer, set `STOREBILLING_TEST_MSSQL_IMAGE` to another image if it does not
start. The SQLite store tests run in process.

## License

[MIT](LICENSE)
