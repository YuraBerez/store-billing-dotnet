# ADR-0004: Public API tracking and versioning

Status: ACCEPTED
Date: 2026-12-03

## Context

An open-source SDK must not break its users by accident.

## Decision

Use `Microsoft.CodeAnalysis.PublicApiAnalyzers` with `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt` in every package, so a change to the public API fails the build until the files are updated. Follow SemVer. Before 1.0, minor versions may break the API, and every break is listed in `CHANGELOG.md`.

## Consequences

- Every public API change is visible in the pull request diff.
- Releases move unshipped entries to shipped.
