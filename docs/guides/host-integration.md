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

With the PostgreSQL store (`StoreBilling.Entitlements.EntityFrameworkCore`):

- Each store write is one statement that commits at once, also in the middle of your own unit of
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
