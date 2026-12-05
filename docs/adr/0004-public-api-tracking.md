# ADR-0004: Public API tracking and versioning

Status: ACCEPTED
Date: 2026-12-03

## Context

An open-source SDK must not break its users by accident.

## Decision

Use `Microsoft.CodeAnalysis.PublicApiAnalyzers` with `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt` in every package, so a change to the public API fails the build until the files are updated. Follow SemVer. Before 1.0, minor versions may break the API, and every break is listed in `CHANGELOG.md`.

### Extending interfaces

Added 2026-12-06. An interface grows in one of three ways, by who implements it:

- **An interface that hosts implement** (for example `IEntitlementStore`) gets a new member only
  when a correct default body is possible with the current members (a default interface method).
  A host implementation compiles and works without a change; the shipped implementations override
  the default with a better query. Package validation does not report a member with a body.
- **A member that has no correct default body** (for example a query over all subjects) goes into
  a new optional interface (for example `IEntitlementAdminQueries`). The shipped implementations
  implement it; a caller checks for it and hides the feature when it is missing.
- **An interface that only the package implements** (for example `IEntitlementService`, with an
  internal implementation) can get an abstract member. Only a hand-written test fake breaks. Before
  1.0 this is a minor version change: list it under "Changed" in `CHANGELOG.md` and add a narrow
  `CP0006` entry to the package's `CompatibilitySuppressions.xml`. Raise
  `PackageValidationBaselineVersion` after each release and, in the same change, delete the
  `CP0006` entries of that release: the SDK reports a suppression that matches nothing as an
  error, so `dotnet pack` fails while an old entry stays.

## Consequences

- Every public API change is visible in the pull request diff.
- Releases move unshipped entries to shipped.
