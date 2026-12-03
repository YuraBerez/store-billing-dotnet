# ADR-0003: Dependency policy

Status: ACCEPTED
Date: 2026-12-03

## Context

Every dependency of a library becomes a dependency of its users and can cause version conflicts.

## Decision

`StoreBilling` has no package dependencies. `StoreBilling.AppStore` uses only the .NET base library for JWS, X.509 and ES256 plus `Microsoft.Extensions.*.Abstractions` (options, DI, HTTP, logging). `StoreBilling.GooglePlay` adds only the official `Google.Apis.AndroidPublisher.v3` and `Google.Apis.Auth`. A new dependency needs an ADR.

## Consequences

- Small install footprint and few conflicts.
- JWS and JWT handling is written and tested here instead of taken from a JWT package.
