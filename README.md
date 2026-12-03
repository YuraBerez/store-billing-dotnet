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

## Build

```bash
dotnet build StoreBilling.slnx
dotnet test StoreBilling.slnx
```

## License

[MIT](LICENSE)
