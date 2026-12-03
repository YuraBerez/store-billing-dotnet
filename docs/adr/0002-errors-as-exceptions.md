# ADR-0002: Errors as exceptions

Status: ACCEPTED
Date: 2026-12-03

## Context

Callers must tell apart three kinds of failure: forged or invalid data (security), store API failures (often transient), and wrong configuration.

## Decision

Use exceptions derived from `StoreBillingException`: `SignatureVerificationException` for data that is not from the store or does not match the options, `StoreApiException` with `IsTransient` and the store error code, `StoreConfigurationException` for invalid options (also raised by `ValidateOnStart`). Normal results (expired, refunded) are states in the model, not exceptions.

## Consequences

- Idiomatic for .NET; works with `try/catch` and resilience pipelines.
- Expected business states never throw.
- No Result type in the public API.
