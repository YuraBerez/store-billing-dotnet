# Changelog

All notable changes are listed here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- Targets `net8.0` and `net10.0`.
- Solution, CI (lint, tests, content check) and release workflow.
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

### Changed

- `ToString()` of `PurchaseProof`, `PurchaseSnapshot` and `SubscriptionSnapshot` hides tokens.
- ADR-0003 allows `Microsoft.Extensions.DependencyInjection.Abstractions` in the core; ADR-0001
  says the App Store adapter keeps no API token cache.
