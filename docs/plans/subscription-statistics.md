# Plan: subscription statistics queries

Status: IMPLEMENTED (see "Implementation notes" at the end). Depends on [ADR-0010](../adr/0010-subscription-event-history.md) and [subscription-events](subscription-events.md).
Consumer: an admin dashboard that shows active by store, new, auto-renew off, expirations, churn and trial to paid, for any interval (for example "today so far" against "yesterday at the same elapsed time") and as a per-day series.

## Implementation plan

**Approach.** New optional interface `ISubscriptionStatisticsQueries` in `StoreBilling.Entitlements/Storage/`, next to `ISubscriptionEventQueries`. The in-memory store and every EF Core store implement it, and `UseInMemoryStore()` and each `Use…Store` register it. A host store does not implement it, and the dashboard hides the feature. Time zones: the store never groups by day in SQL. The core primitive counts one half-open UTC interval `[From, To)`. A pure `StatisticsDays` helper turns local dates and `TimeZoneInfo` into UTC day bounds (DST gives 23 or 25 hours) for the per-day series. SQL filters by UTC bounds. For the series the store reads only the projected `OccurredAt` of the matching rows and counts them with a binary search on the day bounds. So there is no `AT TIME ZONE` (PostgreSQL and SQL Server use different zone names) and SQLite works the same. Memory use is the number of days.

**Contracts** (`StoreBilling.Entitlements`).
```csharp
Task<ActiveSubscriptions> GetActiveSubscriptionsAsync(StoreEnvironments environments, DateTimeOffset now, CancellationToken ct = default);
Task<SubscriptionPeriodStatistics> GetPeriodStatisticsAsync(PeriodStatisticsQuery query, CancellationToken ct = default);   // one interval
Task<IReadOnlyList<DailyStatistics>> GetDailyStatisticsAsync(DailyStatisticsQuery query, CancellationToken ct = default);   // whole local days
record PeriodStatisticsQuery { required DateTimeOffset From; required DateTimeOffset To /*exclusive*/; required DateTimeOffset Now; StoreEnvironments Environments = Production; Store? Store; TimeSpan TrialConversionWindow = 3 days; }
record DailyStatisticsQuery { required DateOnly From; required DateOnly To /*inclusive*/; required DateTimeOffset Now; TimeZoneInfo TimeZone = Utc; StoreEnvironments Environments = Production; Store? Store; }
record ActiveSubscriptions(IReadOnlyDictionary<Store,int> ByStore, int Subjects);   // Subjects = distinct over all stores
record SubscriptionPeriodStatistics(int Started, int StartedTrials, int Resubscribed, int AutoRenewDisabled, int AutoRenewEnabled, int Expired, int Lost, int ActiveAtStart, int Churned, int TrialCohort, int TrialConverted);
record DailyStatistics(DateOnly Day, DateTimeOffset StartsAt, DateTimeOffset EndsAt, ...the same counters except ActiveAtStart and Churned)   // the series counts each day as an interval;
```
`Now` has no default (tests fix the clock). `From >= To`, an interval over 400 days, a window below zero, or `Environments.None` throws. `To > Now` is not an error: `To` is moved back to `Now` (nothing happened after it), and an interval that is empty after that gives zeros. A caller counts "same elapsed time" as `[D 00:00, D + (Now - today 00:00))` for day D (local midnights converted to UTC by the caller or by `StatisticsDays`), and the same for last week or month. The series is optional and keeps whole days. `Churn rate` = `Churned / ActiveAtStart`, computed by the caller (no divide by zero in the store). Daily churn is not offered (see questions). Churn for an interval is `Churned / ActiveAtStart` at its `From`.

**Semantics** (all on the history rows; `Transitions` = the events plus the query-time ends below).
- Active by store: `store_grants` where `Kind = Subscription`, `SupersededBy` null, `GrantsAccess(now)` (the same expression as `CountStoreGrantSubjectsAsync`), environment in set. `SELECT DISTINCT store, subject_type, subject_id`, then `GROUP BY store`. `Subjects` = distinct `(subject_type, subject_id)` over all stores.
- Query-time end: a chain with `ended_at` null whose head grant (`store_key = head_store_key`, superseded or not) has status `Active` or `GracePeriod` and `GracePeriodEndsAt ?? ExpiresAt <= Now` gives one synthetic `Expired` at that time. Needed because a superseded Google token never gets an end snapshot.
- Gain events: `Started`, `Resubscribed`, `Recovered`. Loss events: `OnHold`, `Expired`, `Refunded`, `Revoked` (on hold loses access, Recovered returns it). `Started` = new subscriptions (`IsFreeTrial` splits trials); a legacy chain has none. Counts are events in `[From, To)` by `OccurredAt`: `Started`, `Resubscribed`, `AutoRenewDisabled` (intent, a flip off, on, off counts twice), `AutoRenewEnabled`, `Expired` (events plus synthetic), `Lost` (all loss events).
- `ActiveAtStart` (at T = `From`): chains in the environment set where (a gain event with `OccurredAt <= T`, or `is_legacy` and `started_at` null or `<= T`) and no loss event with `OccurredAt` after the last gain (or any, if none) and `<= T`. A legacy chain (no gain or loss event) counts only if its head grant gives access at T: status `Active` or `GracePeriod`, `GracePeriodEndsAt ?? ExpiresAt > T`, and `started_at` null or `<= T`. So a legacy chain that was created from an already ended grant (`Expired`, `Revoked`, `Refunded`, `OnHold`) is never in the denominator. A legacy chain is in the denominator and never in new. Subquery: `MAX(OccurredAt)` of gain events by chain, then `NOT EXISTS` of a loss. `Churned` = those chains with a loss event in `[From, To)`. So `Churned <= ActiveAtStart`.
- Trial to paid: cohort = `Started` events with `IsFreeTrial`, `ExpiresAt` not null and `ExpiresAt + Window <= Now` (matured only), by `OccurredAt` in the interval. Converted = a `Renewed` event of the chain with `IsFreeTrial = false` and `OccurredAt <= ExpiresAt + Window` (`ExpiresAt` of `Started`; `OccurredAt` is the paid period start, never `ObservedAt`, so a late refresh by the host does not change the result). Do the add in C#, never in SQL (the SQLite time is a long). Two projected queries (cohort; first paid `Renewed` of the cohort chains, `EXISTS` on the cohort), joined in memory. The cohort day is the trial start day.

**Data.** No new columns or tables. One index change in `EntitlementsModel` (history is unreleased, so no extra migration step): `ix_events_type_time` becomes `(environment, type, occurred_at)`. Chain reads use the existing `ux_events_event`, `ix_chains_started`, `ix_chains_ended` and the grant unique key. README and host guide say: Google return = new chain, App Store return = `Resubscribed`, active by store is the state now only.

**Files.** Core: `Storage/ISubscriptionStatisticsQueries.cs`, `Storage/SubscriptionStatistics.cs` (records), internal `StatisticsDays` and `StatisticsMath`, `InMemoryEntitlementStore`. EF: `EntityFrameworkEntitlementStore` (partial file `.Statistics.cs`), `EntitlementsModel`. `PublicAPI.Unshipped.txt` in core, EF and the 3 providers, CHANGELOG, README, `docs/guides/host-integration.md`.

**Tests.** Shared suite in `StoreBilling.Entitlements.EntityFrameworkCore.Shared`, run on in-memory and the 3 providers: active by store (superseded, grace, expired, two stores of one subject, sandbox); each counter; `Environments` filter; Google upgrade is not new or churn; Google return = new plus one loss; App Store return = `Resubscribed`; query-time end; legacy chain in `ActiveAtStart` only with an access-giving head grant (legacy chain with an `Expired` or `Revoked` head: not counted), never in `Started`; interval `[D 00:00, D + elapsed)` against whole-day counts; the series sum equals the interval over the same days; loss then recovered inside the range; trial cohort immature, converted by billing retry inside and outside the window, and a conversion observed after the window with `OccurredAt` inside it (converted). Unit tests for `StatisticsDays` and interval validation: UTC+0, +14, -12, DST spring and fall days, range edges. Provider tests check that the SQL translates (no client evaluation).

**Risks and open questions.**
1. Daily churn is left out (needs a start state for each day). Total only. Accept?
2. Trial converted by an upgrade in the trial (`PlanChanged`, no `Renewed`) counts as not converted. Accept?
3. Resubscribe within the same range after a loss: it is in `Churned` (the loss happened). Accept?
4. An interval over 400 days throws. Is the limit right?
5. Tie of equal `OccurredAt` between a gain and a loss counts the loss after the gain.

## Appendix: round 1 changes

- Trial to paid uses `Renewed.OccurredAt`, not `ObservedAt`.
- Legacy chains with no events count in `ActiveAtStart` only with an access-giving head grant at T.
- The API takes an explicit half-open UTC interval (`GetPeriodStatisticsAsync`). `GetDailyStatisticsAsync` keeps the local-day series. The old `Total` plus `Days` result is split in two calls.

## Implementation notes

- `DailyStatisticsQuery` also has `TrialConversionWindow` (the series counts trials too).
- The 400 day limit of the series counts days (at most 400 days in the range).
- An interval that starts at or after `Now` gives zeros (no exception).
- `ActiveAtStart` counts events strictly before `From` (an event at `From` belongs to the interval), so `Churned <= ActiveAtStart` holds.
- The SQL filters environments with an equality (no filter when both are asked), because a parameter list of converted enum values does not translate the same on every provider.
- The index `ix_events_type_time` stays `(type, occurred_at)`: SQL Server cannot index the `environment` column, which has no length. Every event read of the statistics filters on a literal list of types (a constant `OR` chain built from the shared type lists of `StatisticsMath`, which translates to `IN`), so it can seek on this index.
- A legacy chain with no gain or loss event before T is in `ActiveAtStart` when its head grant gives access at T or when it has a loss event at or after T (fix round 1).
- Trial to paid: a paid `Renewed` that a recovery from `OnHold` records (an `OnHold` observed before it) starts at the later of its `OccurredAt` and its `ObservedAt` (the `Recovered` time), because the store starts the paid period at the recovery (fix round 1).
