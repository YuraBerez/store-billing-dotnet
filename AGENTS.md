# AGENTS.md — rules for AI coding agents

This file is the single source of truth for AI assistants that work in this repository.

## Project

StoreBilling is a standalone, open-source .NET SDK for App Store, Google Play and Stripe subscriptions.
It has no dependency on, and no knowledge of, any application that uses it. It targets
`net8.0` and `net10.0`; CI runs the tests on both.

## Hard rules

- **No external project references.** Code, comments, docs, samples, test fixtures, commit
  messages, pull request and issue text, and package metadata must not mention any application,
  company project, private repository, internal ticket, cloud resource name or business detail.
  Use neutral placeholders (`com.example.app`, `premium_monthly`). CI rejects forbidden content.
- **Commit identity.** Every commit uses the maintainer's configured `user.name` and
  `user.email` (no `user@host.local` address made from the machine name). No commit or pull
  request names an AI assistant as a co-author (`Co-Authored-By: Claude ...`) or adds a
  "Generated with" line. CI (`scripts/check-commits.sh`) rejects both.
- **No secrets.** Never commit store keys, certificates with private keys, real receipts or
  purchase tokens. Generate synthetic test data in the tests.
- **Public API is a contract.** Every public member has XML docs. Breaking changes go in
  `CHANGELOG.md` and follow SemVer.

## Workflow

1. Branch from `main`; open a pull request into `main` (direct pushes are blocked).
2. Write tests first for new behavior. Cover the happy path, errors and edge cases.
3. Run before you push:

   ```bash
   dotnet build StoreBilling.slnx -c Release        # warnings are errors
   dotnet format StoreBilling.slnx --verify-no-changes --severity warn
   dotnet test StoreBilling.slnx -c Release
   ```

4. Add a `CHANGELOG.md` entry under `[Unreleased]`.

## Layout

```text
src/StoreBilling/             store-neutral model and abstractions (no store SDK dependencies)
src/StoreBilling.AppStore/    App Store implementation
src/StoreBilling.GooglePlay/  Google Play implementation
src/StoreBilling.Stripe/      Stripe implementation (web payments; own REST client, webhook HMAC)
src/StoreBilling.Entitlements/ optional entitlements layer (catalog, grants, access checks; state only in a host-selected store)
src/StoreBilling.Entitlements.EntityFrameworkCore/ EF Core store for the entitlements layer, provider-neutral (model in the host's DbContext, internal SQL dialect)
src/StoreBilling.Entitlements.EntityFrameworkCore.{PostgreSql,SqlServer,Sqlite}/ one database each (dialect, model method, stores, DI)
tests/                        xUnit tests, one project per package (PostgreSQL and SQL Server tests need Docker; SQLite runs in process)
tests/StoreBilling.Entitlements.EntityFrameworkCore.Shared/ EF Core suites compiled into each provider test project
scripts/check-content.sh      forbidden-content check used by CI
scripts/test-retry.sh         runs dotnet test, re-runs failed tests once (flaky-test policy)
```

## CI

`.github/workflows/ci.yml` runs on GitHub-hosted runners: `lint` (build with warnings as
errors + `dotnet format`), `test` (xUnit + coverage), `content-check` and `security` (gitleaks secret scan + vulnerable NuGet packages). All four are required
on `main`. Tests run through `scripts/test-retry.sh`: a failed test is re-run once, and a test that passes on the re-run is reported as flaky (job summary), not failed ([CONTRIBUTING](CONTRIBUTING.md#flaky-tests)). CI tests on Linux only; `cross-platform.yml` runs the tests on Linux, Windows and macOS (by hand, or on a PR that changes chain or certificate code), and `release.yml` needs them on all three before it publishes. A `v*` tag runs `release.yml`, which publishes to NuGet; only a maintainer tags.

## Security checks

- Build: `AnalysisModeSecurity=All` turns every .NET security rule into a build error; NuGetAudit
  fails restore on a known-vulnerable package (direct or transitive).
- CI `security` job: gitleaks scans the full history and the pull request for secrets; the
  vulnerable-package check runs `dotnet list package --vulnerable --include-transitive`.
- GitHub: secret scanning with push protection, CodeQL code scanning (C# and Actions),
  Dependabot alerts and security updates.
- Never suppress a security rule to make the build pass; fix the code, or record the reason in
  a justification next to a narrow suppression.
