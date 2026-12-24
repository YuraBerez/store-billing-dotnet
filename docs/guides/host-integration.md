# Host integration guide

How to turn store notifications into reliable access decisions with StoreBilling. The library is
stateless: it stores nothing, retries nothing and queues nothing. Your host does these jobs. This
guide shows how.

## The rule: a notification is a signal

A notification tells you that something changed. It is not the source of truth. Apple and Google
can send a notification twice, late or in the wrong order, and a notification shows the state at
the time the store sent it.

So do not apply a notification to your data. Use it as a trigger:

1. Read the notification.
2. Ask the store for the current state of the subscription.
3. Write that state (the snapshot) to your data.

The snapshot replaces the old state. Duplicates and order then do not matter: the last fresh
snapshot wins.

```text
store ──► your endpoint ──► inbox (durable) ──► worker ──► fresh snapshot ──► access data
                │                                  │
                │ 2xx only after the write         └─ failure: retry, then dead-letter queue
                └──────────────────────────────────── client app: verify on app start
reconciliation job ───────────────────────────────► fresh snapshot (near or past expiry)
```

## Inbox pattern

The endpoint does only three things: verify, store, answer.

1. Verify the notification. A forged or damaged one throws `SignatureVerificationException`;
   answer with a 4xx and store nothing.
2. Store the notification in an inbox table with a unique key on `NotificationId`. A duplicate
   insert is not an error: treat it as done.
3. Answer 2xx only after the write is durable (committed to the database).

```csharp
using StoreBilling;
using StoreBilling.AppStore;

app.MapPost("/notifications/app-store", async (
    IAppStoreNotificationParser parser,
    IInbox inbox, // your own durable store
    SignedBody body,
    CancellationToken ct) =>
{
    AppStoreNotification notification;
    try
    {
        notification = await parser.ParseAsync(body.SignedPayload, ct);
    }
    catch (SignatureVerificationException)
    {
        return Results.BadRequest(); // never store what failed verification
    }

    // Unique key on NotificationId: the second insert of the same notification does nothing.
    await inbox.AddIfNewAsync(notification.NotificationId, notification.Store, notification.Environment, body.SignedPayload, ct);
    return Results.Ok(); // after the commit, not before
});
```

`IInbox` is your type. StoreBilling does not give you one, because it has no storage.

A worker reads the inbox, not the HTTP request:

- It takes a row, finds the subscription to refresh, gets the fresh snapshot, applies it and marks
  the row done, in one transaction when possible.
- A failure keeps the row and schedules a retry with a growing delay. Retry only when
  `StoreApiException.IsTransient` is true, or the failure is in your own code.
- After a fixed number of attempts the row moves to a dead-letter queue. A person looks at it.
  Do not drop it.
- The work is idempotent: running it twice gives the same result, because it applies a snapshot,
  not a change.

```csharp
public async Task ProcessAsync(InboxRow row, CancellationToken ct)
{
    // Parse again: the stored payload is the proof, and parsing checks the signature.
    AppStoreNotification notification = await parser.ParseAsync(row.SignedPayload, ct);
    if (notification.Transaction is not { } transaction)
    {
        return; // for example a summary: nothing to refresh
    }

    // ProductId and TransactionId are nullable in the signed data. Without them there is nothing
    // to look up, so send the row to the dead-letter queue instead of guessing.
    if (transaction.ProductId is not { } productId || transaction.TransactionId is not { } transactionId)
    {
        throw new InvalidOperationException("The notification has no product ID or transaction ID.");
    }

    // Fresh state from the store, never the state inside the notification.
    var proof = new PurchaseProof(Store.AppStore, productId, transactionId);
    SubscriptionSnapshot snapshot = await verifier.VerifySubscriptionAsync(proof, ct);
    await access.ApplyAsync(snapshot, ct);
}
```

## Why 2xx waits for the durable write

Both stores resend a notification until your endpoint says it got it:

- **App Store.** If your server does not answer with a 2xx status, Apple retries the notification
  a limited number of times with growing delays. The schedule is different in Production and in
  Sandbox. See the Apple documentation for the current schedule. After the last attempt Apple
  stops. The notification is then in the notification history only.
- **Google Play.** Real-time Developer Notifications use Pub/Sub. If a push endpoint does not
  acknowledge a message, Pub/Sub sends it again with a backoff, until the message retention time
  ends. The retention time is a setting of the subscription.

An early 2xx tells the store "done" before it is true. If your database write then fails, the store
does not send the notification again, and the change is lost for good. A late 2xx costs only a
retry. So answer 2xx after the commit, and keep the endpoint fast: do the slow work in the worker.

## Reconciliation

Notifications can be lost (a long outage, a wrong URL, an expired retry window). Do not depend on
them alone. Two periodic checks close the gap:

- **A job that refreshes subscriptions near or past their expiry.** Pick the rows whose
  `ExpiresAt` is close or already past, and whose last fresh snapshot is old. Get a new snapshot
  for each. An expired date with no renewal notification is the normal sign of a lost message.
- **Verification on app start.** The app sends its proof to your backend when it starts, or after
  a purchase. Your backend calls `VerifySubscriptionAsync` and applies the snapshot. This fixes a
  single user fast, without waiting for the job.

```csharp
app.MapPost("/purchases/app-store", async (ISubscriptionVerifier verifier, PurchaseRequest request, CancellationToken ct) =>
{
    var snapshot = await verifier.VerifySubscriptionAsync(
        new PurchaseProof(Store.AppStore, request.ProductId, request.Token), ct);
    // Grant from snapshot.ProductIds, never from request.ProductId (the client sends it).
    return Results.Ok(snapshot.GrantsAccess(TimeProvider.System.GetUtcNow()));
});
```

## Recovery after an outage

When your endpoint was down, find what you missed.

- **App Store.** Read the notification history. Use `AppStoreNotificationHistory`: it pages through
  the history and verifies each notification like a pushed one. For every result with an `Item`,
  put `item.SignedPayload` (the raw payload) in the inbox, the same row as a pushed notification.
  The unique key on `NotificationId` (from `item.Notification.NotificationId`) removes the ones you
  already have. A result with a `Failure` does not stop the recovery: write its reason, page number,
  index and send attempts to the log or the dead-letter queue. The failure has no payload. See "Recovering missed
  notifications" in the README. Apple keeps the history for 180 days in Production and 30 days in
  Sandbox, so recover before that time ends.
- **Google Play.** Google has no notification history. Pub/Sub keeps unacknowledged messages
  until the retention time of the subscription ends, so a short outage loses nothing. For refunds
  and chargebacks that you missed, list the voided purchases with
  `PlayDeveloperApiClient.ListVoidedPurchasesAsync` (at most 30 days back) and remove access for
  each order. See "Recovering missed notifications" in the README. Other state changes come back
  through reconciliation.
- **Stripe.** Stripe retries a webhook for up to three days in live mode and keeps events for 30
  days. Call `IStripeNotificationParser.ListEventsAsync(since, types)` with the exact event types of
  your endpoint (up to 20; Stripe takes no `*` wildcard in this filter) and put each
  `NotificationId` in the inbox; the worker resolves them as usual. See
  [Web purchases with Stripe](#web-purchases-with-stripe).
- **Paddle.** Paddle retries a live webhook up to 60 times over about two days (a sandbox webhook three
  times over about two minutes) and keeps events for 90 days. Call
  `IPaddleNotificationParser.ListEventsAsync(since, types)` and put each `NotificationId` (the event
  ID) in the inbox; the worker resolves them with `GetEventAsync`. A failed delivery can also be
  replayed in the Paddle dashboard. See "Paddle quick start" in the README.

After the recovery, run the reconciliation job once for the outage window.

## Access rules

Decide access only from a fresh snapshot.

- Call `snapshot.GrantsAccess(now)` with the current time. Do not cache the result. Only `Active`
  and `GracePeriod` can grant access, and only until `ExpiresAt` or `GracePeriodEndsAt`.
- Remove access at once on `Refunded` and `Revoked`. Do not wait for the end of the period.
- `Pending`, `OnHold` and `Paused` give no access. `Unknown` also gives none: handle it as an alert,
  not as a grant. Always keep a `default` branch when you switch on `SubscriptionStatus`, because
  new states can come in minor versions.
- Bind the purchase to one account. If `snapshot.AccountToken` is missing, do not grant: a null
  token would match every user who has none. Otherwise compare it with the account token of the
  user who sent the proof, as UUIDs and not as strings: Apple returns the UUID in lower case, and
  your value can have another case. If they differ, do not grant. A store receipt can be sent by
  another user.
- Grant from `snapshot.ProductIds`, not from the product ID in the request.
- On Google Play, acknowledge a purchase only after you granted access. An unacknowledged purchase
  is refunded by Google after about three days. `ISubscriptionVerifier.AcknowledgeAsync` does
  nothing for the App Store, so you can call it for every store.

```csharp
var snapshot = await verifier.VerifySubscriptionAsync(proof, ct);
// A missing token binds to nobody: do not grant, or verify the user in another way.
// Parse both values as UUIDs, so a different letter case does not matter.
if (!Guid.TryParse(snapshot.AccountToken, out var purchaseToken)
    || !Guid.TryParse(currentUser.AccountToken, out var userToken)
    || purchaseToken != userToken)
{
    return Results.Forbid();
}

if (snapshot.GrantsAccess(TimeProvider.System.GetUtcNow()))
{
    await access.GrantAsync(currentUser, snapshot.ProductIds, snapshot.ExpiresAt, ct);
    if (!snapshot.IsAcknowledged)
    {
        await verifier.AcknowledgeAsync(proof, ct); // after granting
    }
}
```

### With StoreBilling.Entitlements

`StoreBilling.Entitlements` applies the rules above for you. Use these calls instead of the
hand-written checks.

| Where | Call | Subject |
|---|---|---|
| Purchase endpoint, app-start verification | `ApplyAsync(snapshot, subject, subjectAccountToken, ct)` | The signed-in user |
| Notification worker | `RefreshAsync(snapshot, ct)` | The owner of the stored grant, or of the grant of `LinkedPurchaseToken` |
| Reconciliation job | `ListStoreGrantsToRefreshAsync`, then verify and `RefreshAsync` | The owner of the stored grant |
| Access check | `HasFeatureAsync`, `GetAccessAsync` | Computed at read time, never cached |

The rules of `ApplyAsync` and `RefreshAsync`:

- A snapshot grants only when its environment is in `EntitlementOptions.AcceptedEnvironments`
  and its account token matches the subject's token. One rule for all stores: two UUIDs compare
  as UUIDs (the letter case does not matter); two other values compare ordinal; one UUID and one
  other value never match; a missing token on either side is `AccountTokenMissing`. Set
  `RequireAccountToken = false` only when your app sends no token.
- The default `AcceptedEnvironments` is Production and Sandbox, because App Review buys in Sandbox
  against your production server. The cost: on a production server, every TestFlight tester and
  every sandbox tester account gets real access without paying, bound to their production account.
  If that is not acceptable, set `AcceptedEnvironments = StoreEnvironments.Production` (App Review
  purchases then give no access on that server), or check `Grant.Environment` in your app.
- Access comes from the line items of the snapshot (or from `ProductIds` when the snapshot has no
  line items), never from the product ID in the request.
- One purchase binds to one subject. A second subject gets `BoundToOtherSubject`; your app decides
  what to show.
- A snapshot that removes access (refunded, revoked, expired, on hold, paused, canceled) for a
  stored grant is always stored under the stored owner, also when the token is missing or
  different. `ApplyResult.BindingIssue` and the Warning event 6003 tell you that a check failed. A
  token check never keeps access alive. When the caller is not the stored owner, the result has no
  grant (`Grant` is `null`): the owner's data is never returned to another subject.
- The newest snapshot wins. A snapshot with an older or equal `ObservedAt` is `Stale`: nothing
  changes, and the result is still a success. Set `ObservedAt` when you build a snapshot yourself;
  without it, the apply time is used.
- A Google Play replacement (`LinkedPurchaseToken`) supersedes the old purchase only when the new
  purchase gives access. A pending, on-hold, paused or expired replacement leaves the old purchase
  its access. Each later apply of the new purchase tries again.
- A replacement never supersedes a linked purchase of another subject (for example, two app
  accounts that use one store account). The old purchase keeps its owner and ends through its own
  snapshots; log event 6008 (Warning) records the skip.

```csharp
// Purchase endpoint.
var snapshot = await verifier.VerifySubscriptionAsync(proof, ct);
var result = await entitlements.ApplyAsync(snapshot, EntitlementSubject.User(user.Id), user.AccountToken, ct);
if (!result.Succeeded || result.BindingIssue is not null)
{
    // The purchase gives this user nothing. See the table below.
    return Results.Problem(result.Outcome.ToString(), statusCode: StatusCodes.Status409Conflict);
}

if (!snapshot.IsAcknowledged)
{
    await verifier.AcknowledgeAsync(proof, ct); // after the grant is stored
}

// Notification worker: no user in the request.
var refreshed = await entitlements.RefreshAsync(snapshot, ct);
if (refreshed.Outcome == ApplyOutcome.NotBound)
{
    // No stored grant yet: find the user from snapshot.AccountToken and call ApplyAsync.
}
```

Map the result of the purchase endpoint to a response:

| Result | Meaning for the caller | Response |
|---|---|---|
| `Applied` or `Stale`, no `BindingIssue` | The caller's grant is stored (or a newer state is) | 200 with the access from `GetAccessAsync` |
| `Applied` with a `BindingIssue` | A removal was stored for the owner; the caller gets nothing | 409 (or 403 for `BoundToOtherSubject`) |
| `BoundToOtherSubject` | The purchase belongs to another user | 409; do not show the other user's data |
| `AccountTokenMissing`, `AccountTokenMismatch` | The purchase is not bound to this user | 403 |
| `EnvironmentNotAccepted` | Sandbox purchase on a Production-only server | 403 |
| `MissingStoreKey` | The snapshot has no key | 400 |

Acknowledge a Google Play purchase only after `Succeeded` (`Applied` or `Stale`). Both mean that the
store holds this state or a newer one. Treat the grants table as sensitive: it holds purchase tokens.

With an EF Core store (`StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql`, `.SqlServer` or
`.Sqlite`):

- Each store write is atomic and commits at once, also in the middle of your own unit of
  work. The store never calls `SaveChanges`. To make a grant and your own rows one unit (for
  example a manual grant and its audit entry), call `Database.BeginTransactionAsync()` first: the
  store joins `Database.CurrentTransaction`, and your commit or rollback covers both.
- A catalog save inside your transaction does not clear `EntitlementCatalogCache`, because the
  save is not committed yet. Call `EntitlementCatalogCache.Invalidate()` after the commit, and not
  after a rollback. Outside a transaction, the save clears the cache itself.
- An `ApplyAsync` in the purchase endpoint does not need a transaction. The compare-and-set is
  atomic alone, and a later retry of the same snapshot gives `Stale`.
- Do not read or change the entitlements tables with your own queries. The entity types are
  internal; a row that your code saves can overwrite a newer state.
- Run the migration that adds the tables before the first deploy that calls the stores.
- On SQLite, a host transaction holds the write lock of the database file until its end, and other
  writers wait. Keep such transactions short. On SQL Server, use `EnableRetryOnFailure` for your
  own transactions; the store already runs its own batches again after a deadlock.
- With `seedCatalogIfEmpty: true`, a stored catalog with other definitions than the in-code catalog
  logs the Warning event 6011, once for each stored version and seed version in a process. If you
  edit the catalog at run time (for example in an admin tool) and keep the seed for an empty
  database, the stored catalog is the newer one and the Warning is expected. Filter it out by its
  log category, which has no other events:

  ```csharp
  builder.Logging.AddFilter(
      "StoreBilling.Entitlements.EntityFrameworkCore.EntityFrameworkEntitlementCatalogStore",
      LogLevel.Error);
  ```

#### Subscription event history

Each `ApplyAsync` and `RefreshAsync` of a subscription also records its event history, in the same
atomic step as the grant (ADR-0010). Read it with `ISubscriptionEventQueries` (scoped; `null` when
your own `IEntitlementStore` does not implement it):

- `FindSubscriptionChainAsync(store, chainId, now)`: the chain summary. The chain ID is
  `StoreGrant.ChainId`.
- `ListSubscriptionEventsAsync(store, chainId)`: the events, oldest first.

Rules that a statistics query must know:

- A chain is one subscription of one subject. App Store: the original transaction ID; a return
  after the end is `Resubscribed` in the same chain. Google Play: an upgrade or a crossgrade while
  the old token still gives access stays in the chain (`PlanChanged`); a new token after the end
  starts a new chain, so it counts as a new subscription. Stripe: the subscription ID; a new
  subscription after a cancellation is a new chain (Stripe data has no link between them).
- `OccurredAt` is the store time of the change: the subscription start for `Started`, the start of
  the new period (the old `ExpiresAt`) for `Renewed`, the end of access for `GracePeriodEntered`,
  `OnHold` and `Expired`, else the snapshot time.
- A plan change that moves the end while more than one day of the old period is left (an upgrade,
  or a Stripe plan change that resets the period) records only `PlanChanged`, not `Renewed`.
- `OnHold` is a loss of access, not an end. `Expired`, `Refunded` and `Revoked` end the chain.
  `EndReason`: `Cancelled` (auto-renew was off), `BillingFailure` (auto-renew was on), `Refunded`,
  `Revoked`, or `Other` (not known, for a grant stored before the history).
- An open chain whose head grant gives access only until a time in the past counts as ended at
  that time. `FindSubscriptionChainAsync` applies this rule; apply it in your own statistics too. A
  superseded Google token is not refreshed, so no snapshot ends its chain when the user returns
  after the end.
- `IsFreeTrial` is true only for a free trial; a paid introductory price is `Introductory` but not
  a free trial.
- History starts at the upgrade. A grant that was stored before gets a chain with `IsLegacy = true`
  and no `Started` event. Count it in the churn denominator when its grant gave access at the start
  of the period, never as a new subscription.

Transactions:

- PostgreSQL and SQL Server: the store locks the chain row until the end of the transaction (your
  transaction when there is one, else its own). Two snapshots of one subscription wait for each
  other; other subscriptions do not wait.
- SQLite: start your own transaction with `BEGIN IMMEDIATE`. `Database.BeginTransactionAsync()`
  does this by default; do not use a deferred transaction (`BEGIN` or `deferred: true`) around a
  store call. A deferred transaction takes the write lock only at its first write, so a second
  writer can read the same chain first, and SQLite then ends one of them with `SQLITE_BUSY`.
  Without your transaction, the store opens its own `BEGIN IMMEDIATE` transaction.

#### Subscription statistics

For a dashboard, `ISubscriptionStatisticsQueries` (scoped; `null` when your own `IEntitlementStore`
does not implement it) counts over the grants and the event history. All times are UTC instants;
the caller turns local days into instants.

- `GetActiveSubscriptionsAsync(environments, now)`: subscriptions that give access at `now`
  (not superseded, `ExpiresAt` or, in a grace period, `GracePeriodEndsAt` after `now`), as distinct
  subjects for each store and over all stores. This is the state now, not at a past time.
- `GetPeriodStatisticsAsync(PeriodStatisticsQuery)`: the counts of one half-open interval
  `[From, To)`. Use it for "today so far" against "yesterday at the same elapsed time": the
  interval of day D is `[D 00:00, D 00:00 + (Now - today 00:00))`, with the local midnights
  converted to UTC (the same for last week or last month). When a local midnight does not exist
  (a clock change at midnight), the day starts at the first valid local time. `StartsAt` of a
  one-day `GetDailyStatisticsAsync` result uses this rule, so you can read the start from there.
- `GetDailyStatisticsAsync(DailyStatisticsQuery)`: the same counts for each local day of a range in
  a `TimeZoneInfo` (a day with a clock change has 23 or 25 hours). The series has no churn: churn
  needs a start state, so ask for it for a whole interval.

Rules for every query:

- `Now` has no default. `To` after `Now` is moved back to `Now`; an interval that is empty after
  that (it starts at or after `Now`) gives zeros. `From` must be before `To`; an interval or a
  range is at most 400 days (`ArgumentException`).
- Production only by default (`Environments`); sandbox is opt-in (`Production | Sandbox`). `Store`
  limits the counts to one store.
- Counts are events by `OccurredAt` (see the rules above): new subscriptions are `Started` events,
  expirations are `Expired` events, losses are `OnHold`, `Expired`, `Refunded` and `Revoked`
  (a chain that goes on hold and then expires counts two losses). Auto-renew off is the intent to
  cancel, not a loss of access; a flip off, on, off counts twice.
- Churn = `Churned / ActiveAtStart`, which the caller divides. `ActiveAtStart` is the chains that
  gave access just before `From`: a gain (`Started`, `Resubscribed`, `Recovered`) with no later loss
  (a loss at the same time counts as later) and no query-time end before `From`. `Churned` is
  those chains that lost access in the interval. It is gross: a chain that is lost and comes back
  inside the interval is churned, and also counts as `Resubscribed` or `Started`.
- Trial to paid: the cohort is the free trials that started in the interval and are mature
  (the trial end plus `TrialConversionWindow`, default 3 days, is not after `Now`). A trial
  converted when its chain has a paid `Renewed` event that starts by the trial end plus the window.
  The check uses the period start (`OccurredAt`), never the time that your job observed it, so
  a late refresh does not change the result. A paid period that starts with a recovery from
  `OnHold` (billing retry or account hold) starts at the recovery (`Recovered`), not at the trial
  end, so a recovery after the window is not a conversion. A trial that moves to another plan in the trial
  (`PlanChanged`, no `Renewed`) counts as not converted.

Store differences for returns:

- Google Play: a user who returns after the end gets a new purchase token, so the return is a
  new chain: it counts as a new subscription (`Started`), and the old chain counts as a loss
  (`Expired`, from its head grant when no snapshot ended it). An upgrade or downgrade while the old
  token still gives access continues the chain: not a start and not a loss.
- App Store: a return keeps the original transaction, so it is `Resubscribed`, not a start. The
  loss before it counts when it happened.
- Stripe: a new subscription after a cancellation is a new chain (a new subscription).

Legacy chains (`IsLegacy`, a grant that was stored before the history) are approximated. They have
no `Started` event, so they are never a new subscription. When no gain or loss event is before the
start, they are in `ActiveAtStart` when their current head grant gives access at that time, or when
they have a loss event at or after it (the loss ends an access that they had until then; it also
counts in `Churned` when it is in the interval). So a past start state uses the current head state
only for a chain with no events. Expect a small error for a start time long before the
upgrade; the error shrinks as the history grows.

#### Admin tools

An admin tool that shows the grants of one user and edits the catalog uses these calls:

| Task | Call |
|---|---|
| Revoke a manual grant on the page of one user | `IEntitlementService.RevokeGrantAsync(subject, grantId, revokedBy, reason)`: `false` when the grant belongs to another subject |
| Limit a reason field | `ManualGrantRequest.MaxReasonLength` (a constant, for `[StringLength]`) |
| Import products into the catalog | `IEntitlementAdminQueries.ListObservedProductsAsync(limit)`: the products that the store grants show, newest first |
| Warn before an entitlement or a product is removed | `CountManualGrantSubjectsAsync(key, now)` and `CountStoreGrantSubjectsAsync(products, now)`: distinct subjects |

Get `IEntitlementAdminQueries` from the service provider (scoped). It is `null` when your own
`IEntitlementStore` does not implement it; hide the feature in that case. The queries read all
grants; do not call them on a request path. The manual count includes grants that start later; the
store count includes only grants that give access now. Pass all products of an entitlement in one
call, so a subject with two products counts once.

## Web purchases with Stripe

`StoreBilling.Stripe` reads Stripe subscriptions and one-time payments. It only reads: your own
code (the Stripe SDK or plain HTTP) creates the Checkout sessions, the customers and the refunds.

### Checkout

1. Create the Checkout session in your backend. Set `client_reference_id` to the account token of
   the user, and set the same value in `subscription_data.metadata[account_token]`
   (`mode=subscription`) or `payment_intent_data.metadata[account_token]` (`mode=payment`). The
   metadata key is `StripeOptions.AccountTokenMetadataKey`.
2. Put `{CHECKOUT_SESSION_ID}` in `success_url`. The web client sends that `cs_…` ID to your
   backend.
3. Your backend calls `VerifySubscriptionAsync` or `VerifyPurchaseAsync` with
   `new PurchaseProof(Store.Stripe, "", sessionId)` and applies the snapshot. Do not grant access
   from the redirect alone: anybody can open the success URL.

The metadata wins over `client_reference_id`. A Payment Link URL can set `client_reference_id` but
not metadata, and the URL is under the control of the client: a user can put the ID of another
account in it. When the payer must be the account holder, use a Checkout session that your backend
creates, not Payment Link URL parameters.

The account token is usually not a UUID. Compare it as an ordinal string when it is not a UUID
(`StoreBilling.Entitlements` does this for you).

### Webhook endpoint

```csharp
using StoreBilling;
using StoreBilling.Stripe;

app.MapPost("/notifications/stripe", async (
    HttpRequest http,
    IStripeNotificationParser parser,
    IInbox inbox, // your own durable store
    CancellationToken ct) =>
{
    // The raw body bytes, before any JSON binding: one changed byte fails the signature.
    using var body = new MemoryStream();
    await http.Body.CopyToAsync(body, ct);

    StripeNotification notification;
    try
    {
        // No Stripe API call here: a Stripe 429 or timeout cannot turn into a webhook 5xx.
        notification = parser.Parse(body.ToArray(), http.Headers["Stripe-Signature"]);
    }
    catch (SignatureVerificationException)
    {
        return Results.BadRequest(); // never store what failed verification
    }

    // Unique key on NotificationId (the event ID, evt_…). The inbox can keep only the ID.
    await inbox.AddIfNewAsync(notification.NotificationId, ct);
    return Results.Ok(); // after the commit
});
```

Recommended event types for the endpoint: `customer.subscription.created`, `.updated`,
`.deleted`, `.paused`, `.resumed`, `invoice.paid`, `invoice.payment_failed`,
`checkout.session.completed`, `checkout.session.async_payment_succeeded`,
`checkout.session.async_payment_failed`, `charge.refunded`, `refund.failed`,
`charge.dispute.created` and `charge.dispute.closed`. Add `payment_intent.succeeded`,
`.payment_failed` and `.canceled` only when you take payments without Checkout: with Checkout they
repeat the Checkout events. Other types give `NotificationKind.Unknown`; answer them with 2xx.

### Worker

```csharp
// The event ID from the inbox. The call is authenticated with the key, so it needs no signature.
StripeNotification notification = await parser.GetEventAsync(eventId, ct);
if (notification.Subscription is { } subscription)
{
    await access.ApplyAsync(subscription, ct);
}
else if (notification.Purchase is { } purchase)
{
    await access.ApplyAsync(purchase, ct);
}
// A transient StoreApiException: retry later. The state is read fresh each time.
```

`GetEventAsync` reads the event, then the current state of the subscription or the payment. A
refund or a dispute finds the owner of the payment: its Checkout session, else its invoice payment
and the subscription of that invoice, else the payment alone. A `payment_intent.*` event of a
subscription invoice (a renewal) gives the subscription, not a purchase. When the invoice lookup is
not available (for example the key has no read access to invoices), log event 4002 is written: the
notification still has the payment state (`Purchase`), so a refund of a one-time payment still
ends access, but it has no subscription snapshot.

Recovery: see [Recovery after an outage](#recovery-after-an-outage). Reconciliation: use
`StripeVerifier.ListSubscriptionsAsync` with `CreatedAfter` or `CustomerId`, and refresh one-time
purchases with `VerifyPurchaseAsync(pi_…)`. A refund older than 30 days is found only that way.

### Access rules for Stripe

- `past_due` is `GracePeriod` until the next payment attempt while Stripe retries, else `OnHold`.
  A subscription with `collection_method = send_invoice` has no automatic retry, so its `past_due`
  state is always `OnHold`. The length of the grace period follows your retry settings in Stripe.
- A refund or a lost dispute of one subscription invoice does not cancel the subscription: the
  snapshot stays live. To end access at once, cancel the subscription in Stripe ("cancel
  immediately"); `customer.subscription.deleted` then gives `Expired`. Only an ended subscription
  becomes `Refunded` (full refund) or `Revoked` (lost dispute).
- A one-time payment is `Refunded` after a full refund or a lost dispute. A partial refund and an
  open dispute keep `Purchased`; `RefundReviewRequested` (a new dispute) lets you act earlier.
- `pause_collection` does not change the Stripe status, so the snapshot stays `Active`.

### Keys

- Use a restricted key (`rk_live_…` or `rk_test_…`) with read access only. The library sends only
  GET requests. Stripe's [permissions reference](https://docs.stripe.com/keys/permissions-reference)
  names the permission of each endpoint that the library calls:

  | Endpoint | Permission |
  |---|---|
  | `GET /v1/subscriptions`, `/v1/subscription_items` | `subscription_read` |
  | `GET /v1/checkout/sessions` | `checkout_session_read` |
  | `GET /v1/payment_intents/{id}` | Payment Intents: Read (not in the reference table; check in the Dashboard) |
  | `GET /v1/disputes` | `dispute_read` |
  | `GET /v1/invoice_payments` | `invoice_read` |
  | `GET /v1/events` | `event_read` |

  The Dashboard shows display names for these permissions (for example "Payment Intents" and
  "Disputes"). Check the names in the Dashboard when you create the key. A missing permission
  gives a non-transient `StoreApiException` with status 403.
- Add two webhook secrets (`whsec_…`) to `WebhookSecrets` while you roll a secret: Stripe keeps the
  old secret active for up to 7 days.
- The library sends its own `Stripe-Version` (`StripeApiVersion.Default`), so a change of the
  account default API version does not change what it reads. Webhook payloads use the account
  version; the parser reads only IDs and stable keys from them.
- Keep the server clock on NTP: the webhook timestamp window is 5 minutes by default.

### Store rules on links to web payments

The library enforces none of these rules. They change often and differ by country. Read the
current text and check your plan with your own lawyer.

- **Apple App Review Guidelines**
  ([guidelines](https://developer.apple.com/app-store/review/guidelines/), read 2026-12-04):
  - 3.1.1: to unlock features or functionality in the app, for example subscriptions or premium
    content, the app must use in-app purchase.
  - 3.1.1(a): apps in some regions can use a StoreKit External Purchase Link Entitlement to link to
    another purchase method. In all other storefronts, except the United States storefront, apps
    and their metadata may not have buttons, external links or other calls to action that send
    customers to purchase methods other than in-app purchase. The United States storefront needs
    no entitlement for such buttons and links.
  - 3.1.3: apps in that section may not encourage users to use another purchase method in the app,
    except on the United States storefront and as 3.1.1(a) and 3.1.3(a) allow.
  - 3.1.3(b) Multiplatform Services: an app that operates on more than one platform may let users
    use content, subscriptions or features that they bought on other platforms or on your web site,
    provided those items are also available as in-app purchases in the app. This rule has no
    United States exception: to honor web-bought access in an iOS app, sell the same access as an
    in-app purchase too.
- **Google Play Payments policy**
  ([policy](https://support.google.com/googleplay/android-developer/answer/9858738), read
  2026-12-04):
  - Section 2: in-app digital goods and subscriptions must use Google Play's billing system, unless
    section 3, 8 or 9 applies.
  - Section 4: apps may not lead users to a payment method other than Google Play's billing system.
  - Sections 8 and 9: in eligible regions, apps enrolled in the alternative billing or the external
    offers programs can offer another billing system or link out, under extra terms.
  - United States: a separate page
    ([US update](https://support.google.com/googleplay/android-developer/answer/15582165), read
    2026-12-04) says that as of 29 October 2025 Google does not require Google Play Billing for apps
    in the US. Developers enrolled in the US alternative billing program report transactions and pay
    service fees from 1 October 2026; by the 21 October 2026 update, developers enrolled in external
    content links have until 1 February 2027 to report downloads and pay the fees. The page changes
    often: read it again before you rely on a date.
- Access bought on the web can be used in the mobile apps through your shared access data (for
  example `StoreBilling.Entitlements`). Whether the app may say so, or link to the web, depends on
  the rules above.

## Resilience handlers

The SDK sets a timeout on each HTTP client. `AddAppStore` and `AddGooglePlay` take an optional
`configureHttpClient` callback that gets the `IHttpClientBuilder`, so the host can add a
resilience handler (for example `AddStandardResilienceHandler()` from
`Microsoft.Extensions.Http.Resilience`).

The SDK cuts every call at 30 seconds. That limit covers the whole handler pipeline, with all
retries and back-off waits. A host that sets a longer total timeout still gets the 30 second
cut. The cut gives a transient `StoreApiException`: its `InnerException` is an
`OperationCanceledException` (API clients) or a `TimeoutException` inside an
`HttpRequestException` (the Google token and key requests).

Recommended setup:

- Keep one total-request timeout and one retry strategy. The total budget must fit inside
  30 seconds: per-attempt timeout times the number of attempts, plus back-off, below 30 seconds.
  For example: 3 attempts, 8 seconds each, 1 second of back-off between them.
- To get a longer limit on the App Store and Google Play API clients, set it in the
  `configureHttpClient` callback with `.ConfigureHttpClient(c => c.Timeout = ...)`. This runs
  after the SDK default. The limit of the Google auth client is fixed at 30 seconds.
- Retry only calls that are safe to repeat. Read and verify calls are. For any call that
  changes state at the store, check that the repeat is safe before you enable retries.
- Add the handler for the API clients through `configureHttpClient`. It reaches only the API
  client (`AppStoreServerApiClient` or `PlayDeveloperApiClient`).
- Google Play also makes token and signing-key requests. They use the named client
  `StoreBilling.GooglePlay.Auth`, which `configureHttpClient` does not reach. Add a handler to
  it the same way:

  ```csharp
  services.AddHttpClient("StoreBilling.GooglePlay.Auth")
      .AddResilienceHandler("play-auth", builder => builder
          .AddTimeout(TimeSpan.FromSeconds(8))
          .AddRetry(new HttpRetryStrategyOptions { MaxRetryAttempts = 2 }));
  ```

  A retry here is safe: the OAuth token request and the key fetch do not change state at
  Google.

A timeout from such a handler is a transient error. The SDK maps `TimeoutException` and
`Polly.Timeout.TimeoutRejectedException` to `StoreApiException` with `IsTransient` set to `true`
(the original exception is the `InnerException`). The SDK matches the Polly type by its full name
and has no Polly dependency. A request that the caller cancels with its own token is not a
timeout: it still throws `OperationCanceledException`.

## Monitoring

Watch these signals. Each one points to a different fault.

| Signal | What it shows | Action |
|---|---|---|
| Dead-letter queue size above zero | Work that retries could not finish | Read the cause, fix it, replay the rows |
| Age of the oldest inbox row | The worker is slow or stopped | Check the worker and the store API errors |
| No notification from a store for longer than usual | The endpoint, the URL or the store push is broken | Send a test notification (`RequestTestNotificationAsync` for the App Store), then check the history |
| Reconciliation mismatches | A snapshot differs from your data, so a notification was lost or applied wrongly | Count them per day. A rise means lost notifications |
| Rate of `SignatureVerificationException` | Forged traffic or a wrong bundle ID, environment or root certificate setting | Check the options |
| Rate of transient `StoreApiException` | The store API is slow, or you hit a rate limit | Add backoff to the worker and the `HttpClient` |

Log the `NotificationId`, the store and the environment. Never log a purchase token, a signed
payload or an API key.
