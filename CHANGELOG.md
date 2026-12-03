# Changelog

All notable changes are listed here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- Targets `net8.0` and `net10.0`.
- Solution, CI (lint, tests, content check) and release workflow.
- Security checks: security analyzers as build errors, NuGetAudit, gitleaks and vulnerable-package scan in CI.
- `SubscriptionSnapshot`, `SubscriptionStatus`, `Store` and `StoreEnvironment` in `StoreBilling`.
- Core types: `StoreEnvironments`, `PurchaseProof`, `ISubscriptionVerifier`, `IStoreVerifier`,
  `CompositeSubscriptionVerifier`, `PurchaseSnapshot`, `LineItem`, `PurchaseState`, `Ownership`,
  `OfferType`, `RevocationReason`, `StoreNotification` and `NotificationKind`.
- Exceptions: `StoreBillingException`, `SignatureVerificationException`, `VerificationFailure`,
  `StoreApiException` and `StoreConfigurationException`.
- New optional fields on `SubscriptionSnapshot` (latest transaction, start date, renewal product,
  offer type, price, currency, ownership, revocation reason).
- Public API tracking with `Microsoft.CodeAnalysis.PublicApiAnalyzers` (`PublicAPI.*.txt` files).
- `StoreBilling` references `Microsoft.Extensions.DependencyInjection.Abstractions`.
- `StoreBilling.AppStore`: `AppStoreOptions`, raw models (`JwsTransaction`, `JwsRenewalInfo`,
  `NotificationPayload`, `NotificationData`) with source-generated `System.Text.Json` metadata.
- `SignedDataVerifier`: verifies signed transactions, renewal info and notification payloads (ES256
  only, `x5c` chain to the embedded Apple Root CA - G3 through the pinned `x5c[1]`, Apple
  certificate extensions, P-256 signature in IEEE P1363 format, bundle ID, app Apple ID for
  Production notifications, accepted environments). StoreKit testing data (`Xcode`,
  `LocalTesting`) is rejected. Optional online revocation check that fails closed.
- `StoreBilling.AppStore` references `Microsoft.Extensions.Options` and
  `Microsoft.Extensions.Logging.Abstractions`.

### Changed

- `ToString()` of `PurchaseProof`, `PurchaseSnapshot` and `SubscriptionSnapshot` hides tokens.
- ADR-0003 allows `Microsoft.Extensions.DependencyInjection.Abstractions` in the core; ADR-0001
  says the App Store adapter keeps no API token cache.
