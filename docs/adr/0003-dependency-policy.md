# ADR-0003: Dependency policy

Status: ACCEPTED
Date: 2026-12-03

## Context

Every dependency of a library becomes a dependency of its users and can cause version conflicts.

## Decision

- `StoreBilling` has no package dependencies.
- Store packages may use `Microsoft.Extensions.Http`, `Microsoft.Extensions.Options` and
  `Microsoft.Extensions.Logging.Abstractions` (DI, typed HTTP clients, options validation,
  logging).
- `StoreBilling.AppStore` uses the .NET base library for JWS, X.509 and ES256; no JWT package.
- `StoreBilling.GooglePlay` adds only `Google.Apis.Auth` (ADR-0005).
- A new dependency needs an ADR.

## Consequences

- Small install footprint and few conflicts.
- JWS and JWT handling is written and tested here.
