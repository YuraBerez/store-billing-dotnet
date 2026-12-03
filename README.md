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

## Build

```bash
dotnet build StoreBilling.slnx
dotnet test StoreBilling.slnx
```

## License

[MIT](LICENSE)
