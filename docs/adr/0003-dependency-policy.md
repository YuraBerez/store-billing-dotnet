# ADR-0003: Dependency policy

Status: ACCEPTED
Date: 2026-12-03

## Context

Every dependency of a library becomes a dependency of its users and can cause version conflicts.

## Decision

- `StoreBilling` has no package dependencies, with one exception: `Microsoft.Extensions.DependencyInjection.Abstractions`
  (amended 2026-12-03). It holds the `AddStoreBilling()` registration and the builder that store
  packages extend. It has no further dependencies, and no other package may be added to the core.
- Store packages may use `Microsoft.Extensions.Http`, `Microsoft.Extensions.Options` and
  `Microsoft.Extensions.Logging.Abstractions` (DI, typed HTTP clients, options validation,
  logging).
- `StoreBilling.AppStore` uses the .NET base library for JWS, X.509 and ES256; no JWT package.
- `StoreBilling.GooglePlay` adds only `Google.Apis.Auth` (ADR-0005). Note (2026-12-03, version
  1.78.0): it brings `Google.Apis`, `Google.Apis.Core`, `Newtonsoft.Json` and `System.Management`
  transitively. NuGetAudit and the CI vulnerable-package check cover them. No other direct
  dependency is added.
- `StoreBilling.Entitlements` (amended 2026-12-04, ADR-0006) may use `StoreBilling`,
  `Microsoft.Extensions.Options` and `Microsoft.Extensions.Logging.Abstractions`. It does not
  depend on a store package.
- `StoreBilling.Entitlements.EntityFrameworkCore` (amended 2026-12-04, ADR-0006) adds only
  `Microsoft.EntityFrameworkCore.Relational`: the lowest supported major for each target
  framework (8.0.x for `net8.0`, 10.0.x for `net10.0`). The host brings the database provider.
- `StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql`, `.SqlServer` and `.Sqlite` (amended
  2026-12-10, ADR-0009) reference only the core package of the same version. They add no
  third-party dependency; the host brings the EF Core provider.
- `StoreBilling.Stripe` (amended 2026-12-04, ADR-0008) may use only the `Microsoft.Extensions.*`
  packages above. It adds no store dependency: no `Stripe.net`, no JSON package.
- `StoreBilling.Paddle` (amended 2026-12-24, ADR-0011) may use only the `Microsoft.Extensions.*`
  packages above. It adds no store dependency: no Paddle SDK, no JSON package.
- A new dependency needs an ADR.

## Consequences

- Small install footprint and few conflicts.
- JWS and JWT handling is written and tested here.
