# StoreBilling

Server-side .NET SDK for App Store and Google Play subscriptions.

> Status: early development. The API is not stable before 1.0.

## Why

Apple publishes its App Store Server Library for Swift, Java, Python and Node, but not for .NET.
Google publishes a generated .NET client for the Play Developer API, but no store-neutral model.
StoreBilling gives a .NET backend one way to verify purchases and handle store notifications for
both stores.

Targets .NET 8 and .NET 10.

## Packages

| Package | Purpose |
|---|---|
| `StoreBilling` | Store-neutral subscription model and abstractions |
| `StoreBilling.AppStore` | Signed data (JWS) verification, App Store Server API, Server Notifications v2 |
| `StoreBilling.GooglePlay` | `purchases.subscriptionsv2`, Real-time Developer Notifications |

## Planned scope

- Verify signed transactions, renewal info and notifications from the App Store.
- Read and acknowledge Google Play subscriptions; parse Real-time Developer Notifications.
- Map both stores to one `SubscriptionSnapshot` with a `SubscriptionStatus`.
- Dependency-injection extensions for ASP.NET Core hosts.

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

## Recovering missed notifications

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

## Guides

- [Host integration guide](docs/guides/host-integration.md): inbox, retries, reconciliation, recovery
  after an outage, access rules and monitoring.

## Build

```bash
dotnet build StoreBilling.slnx
dotnet test StoreBilling.slnx
```

## License

[MIT](LICENSE)
