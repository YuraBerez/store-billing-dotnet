using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.Paddle.Logging;

namespace StoreBilling.Paddle;

/// <summary>
/// Verifies Paddle subscriptions and one-time transactions with the Paddle API and maps them to the
/// store-neutral snapshots.
/// </summary>
/// <remarks>
/// <para>
/// Proof tokens: <see cref="VerifySubscriptionAsync"/> takes a subscription ID (<c>sub_…</c>) or the ID of a
/// transaction of a subscription (<c>txn_…</c>); <see cref="VerifyPurchaseAsync"/> takes the ID of a one-time
/// transaction (<c>txn_…</c>). An empty <see cref="PurchaseProof.ProductId"/> means no product check; else it
/// must equal the product (<c>pro_…</c>) or the price (<c>pri_…</c>) of an item.
/// </para>
/// <para>
/// Account token: the <c>custom_data</c> value under <see cref="PaddleOptions.AccountTokenCustomDataKey"/> of
/// the subscription, on every entry point (<c>sub_…</c> or <c>txn_…</c> proof, the list, a notification). With a
/// <c>txn_…</c> proof the transaction is read too, and the token is <see langword="null"/> (no grant) when the
/// transaction has a different token, or when only the transaction has one (a conflict is logged, event 3001).
/// A client can set <c>custom_data</c> in Paddle.js, so the token is only as trustworthy as the way you created
/// the transaction: create it on the server. Compare the token with the signed-in user: an ID is not a secret.
/// </para>
/// <para>
/// A Paddle object has no live flag: the API host and key (<see cref="PaddleOptions.Environment"/>) decide the
/// environment, and a key of the other environment gets 401 or 403. <c>past_due</c> is
/// <see cref="SubscriptionStatus.OnHold"/> (no access). A canceled subscription is <see cref="SubscriptionStatus.Refunded"/>
/// or <see cref="SubscriptionStatus.Revoked"/> when its last completed transaction has an approved full refund or
/// chargeback; a refund of a live subscription changes nothing (cancel it in Paddle to end access). The price is the
/// list price of one item (before tax and discounts), in a currency that Paddle lists (else <see langword="null"/>).
/// For <see cref="SubscriptionStatus.Expired"/>, <see cref="SubscriptionStatus.Refunded"/> and
/// <see cref="SubscriptionStatus.Revoked"/>, <see cref="SubscriptionSnapshot.ExpiresAt"/> is <c>canceled_at</c> (when the
/// cancel was used), not the end of paid access: a scheduled cancel can end later, so do not use it to compute
/// paid-through time. An active subscription with no end time is <see cref="SubscriptionStatus.Unknown"/>, never
/// unlimited access. Paddle has no acknowledgement: <see cref="AcknowledgeAsync"/>
/// does nothing. <see cref="SubscriptionSnapshot.ObservedAt"/> is the clock time just before the request that read the state.
/// </para>
/// </remarks>
public sealed class PaddleVerifier : IStoreVerifier
{
    private readonly PaddleApiClient client;
    private readonly PaddleOptions options;
    private readonly StoreEnvironment environment;
    private readonly ILogger logger;

    /// <summary>Creates the verifier.</summary>
    /// <param name="client">The Paddle API client.</param>
    /// <param name="options">The Paddle options.</param>
    /// <param name="logger">The logger.</param>
    public PaddleVerifier(PaddleApiClient client, IOptions<PaddleOptions> options, ILogger<PaddleVerifier> logger)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        this.client = client;
        this.options = options.Value;
        this.logger = logger;
        environment = this.options.Environment
            ?? throw new StoreConfigurationException("PaddleOptions.Environment is required.");
    }

    /// <inheritdoc />
    public Store Store => Store.Paddle;

    /// <inheritdoc />
    public async Task<SubscriptionSnapshot> VerifySubscriptionAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        var token = CheckProof(proof, "sub_");
        PaddleTransaction? transaction = null;
        var subscriptionId = token;
        if (IsTransaction(token))
        {
            transaction = await client.GetTransactionAsync(token, ct).ConfigureAwait(false);
            subscriptionId = PaddleIds.IsValid(transaction.SubscriptionId)
                ? transaction.SubscriptionId!
                : throw new SignatureVerificationException(VerificationFailure.MalformedData, "The transaction does not belong to a subscription.");
        }

        var observedAt = client.TimeProvider.GetUtcNow();
        var subscription = await client.GetSubscriptionAsync(subscriptionId, ct).ConfigureAwait(false);
        CheckProduct(subscription.Items?.Select(i => i?.Price), proof.ProductId);
        var accountToken = AccountToken(subscription, transaction);
        return await SnapshotAsync(subscription, accountToken, transaction?.Id, ct).ConfigureAwait(false) with { ObservedAt = observedAt };
    }

    /// <inheritdoc />
    public async Task<PurchaseSnapshot> VerifyPurchaseAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        var token = CheckProof(proof, "txn_");
        if (!IsTransaction(token))
        {
            throw new SignatureVerificationException(VerificationFailure.MalformedData, "The proof token must be a txn_ Paddle ID.");
        }

        var observedAt = client.TimeProvider.GetUtcNow();
        var transaction = await client.GetTransactionAsync(token, ct).ConfigureAwait(false);
        if (transaction.SubscriptionId is not null)
        {
            throw new SignatureVerificationException(VerificationFailure.MalformedData, "The transaction belongs to a subscription: verify the subscription.");
        }

        CheckProduct(transaction.Items?.Select(i => i?.Price), proof.ProductId);
        var end = transaction.Status == "completed"
            ? await EndOfAsync(token, ct).ConfigureAwait(false)
            : PaddleMapper.EndKind.None;
        var snapshot = PaddleMapper.ToPurchase(transaction, environment, PaddleMapper.CustomDataValue(transaction.CustomData, options.AccountTokenCustomDataKey), end);
        return snapshot with { ObservedAt = observedAt };
    }

    /// <summary>Paddle has no acknowledgement: this does nothing (after it checks the proof is a Paddle proof).</summary>
    /// <param name="proof">The proof.</param>
    /// <param name="ct">The cancellation token.</param>
    public Task AcknowledgeAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(proof);
        CheckStore(proof);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Lists subscriptions (for reconciliation), oldest ID first, with the current state. Each snapshot costs the calls of
    /// <see cref="VerifySubscriptionAsync"/> for a canceled subscription (two more), so filter by status.
    /// </summary>
    /// <param name="query">The filters.</param>
    /// <param name="ct">The cancellation token.</param>
    public async IAsyncEnumerable<SubscriptionSnapshot> ListSubscriptionsAsync(
        PaddleSubscriptionQuery query,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        string? after = null;
        while (true)
        {
            var observedAt = client.TimeProvider.GetUtcNow();
            var page = await client.ListSubscriptionsAsync(query, after, ct).ConfigureAwait(false);
            var subscriptions = page.Data?.Where(s => PaddleIds.IsValid(s?.Id)).ToArray() ?? [];
            foreach (var subscription in subscriptions)
            {
                var accountToken = PaddleMapper.CustomDataValue(subscription.CustomData, options.AccountTokenCustomDataKey);
                yield return await SnapshotAsync(subscription, accountToken, null, ct).ConfigureAwait(false) with { ObservedAt = observedAt };
            }

            if (!page.HasMore || subscriptions.Length == 0)
            {
                yield break;
            }

            after = subscriptions[^1].Id;
        }
    }

    // One rule for every entry point: the token of the subscription. A txn_ proof also reads the transaction; a
    // token that only the transaction has, or that differs, gives no token (and so no grant). Fail closed.
    private string? AccountToken(PaddleSubscription subscription, PaddleTransaction? transaction)
    {
        var fromSubscription = PaddleMapper.CustomDataValue(subscription.CustomData, options.AccountTokenCustomDataKey);
        var fromTransaction = PaddleMapper.CustomDataValue(transaction?.CustomData, options.AccountTokenCustomDataKey);
        if (fromTransaction is null || string.Equals(fromSubscription, fromTransaction, StringComparison.Ordinal))
        {
            return fromSubscription;
        }

        if (fromSubscription is null)
        {
            PaddleLog.AccountTokenOnTransactionOnly(logger);
        }
        else
        {
            PaddleLog.AccountTokenConflict(logger);
        }

        return null;
    }

    private async Task<SubscriptionSnapshot> SnapshotAsync(PaddleSubscription subscription, string? accountToken, string? knownTransactionId, CancellationToken ct)
    {
        if (subscription.Status != "canceled")
        {
            return PaddleMapper.ToSubscription(subscription, environment, accountToken, latestTransactionId: knownTransactionId);
        }

        // A canceled subscription is Refunded or Revoked when its latest completed transaction was refunded or charged back in full.
        var page = await client.ListCompletedTransactionsAsync(subscription.Id!, cancellationToken: ct).ConfigureAwait(false);
        var latest = page.Data?.FirstOrDefault(t => PaddleIds.IsValid(t?.Id))?.Id;
        var end = latest is null ? PaddleMapper.EndKind.None : await EndOfAsync(latest, ct).ConfigureAwait(false);
        return PaddleMapper.ToSubscription(subscription, environment, accountToken, end, latest ?? knownTransactionId);
    }

    private async Task<PaddleMapper.EndKind> EndOfAsync(string transactionId, CancellationToken ct)
    {
        string? after = null;
        var end = PaddleMapper.EndKind.None;
        while (true)
        {
            var page = await client.ListAdjustmentsAsync(transactionId, after, ct).ConfigureAwait(false);
            var adjustments = page.Data?.Where(a => a is not null).ToArray() ?? [];
            foreach (var adjustment in adjustments)
            {
                if (adjustment is { Status: "approved", Type: "full" })
                {
                    if (adjustment.Action == "chargeback")
                    {
                        return PaddleMapper.EndKind.ChargedBack;
                    }

                    if (adjustment.Action == "refund")
                    {
                        end = PaddleMapper.EndKind.Refunded;
                    }
                }
            }

            if (!page.HasMore || adjustments.Length == 0 || !PaddleIds.IsValid(adjustments[^1].Id))
            {
                return end;
            }

            after = adjustments[^1].Id;
        }
    }

    private static bool IsTransaction(string token) => token.StartsWith("txn_", StringComparison.Ordinal);

    private static void CheckStore(PurchaseProof proof)
    {
        if (proof.Store != Store.Paddle)
        {
            throw new StoreConfigurationException($"The Paddle verifier cannot verify a proof for store {proof.Store}.");
        }
    }

    private static string CheckProof(PurchaseProof proof, string objectPrefix)
    {
        ArgumentNullException.ThrowIfNull(proof);
        CheckStore(proof);
        var token = proof.Token;
        if (!PaddleIds.IsValid(token) || !(token.StartsWith(objectPrefix, StringComparison.Ordinal) || IsTransaction(token)))
        {
            throw new SignatureVerificationException(
                VerificationFailure.MalformedData, $"The proof token must be a {objectPrefix} or a txn_ Paddle ID.");
        }

        return token;
    }

    private static void CheckProduct(IEnumerable<PaddlePrice?>? prices, string? productId)
    {
        if (string.IsNullOrEmpty(productId))
        {
            return;
        }

        if (prices?.Any(p => p is not null && (p.ProductId == productId || p.Id == productId)) != true)
        {
            throw new SignatureVerificationException(VerificationFailure.ProductMismatch, "No item has the product or the price of the proof.");
        }
    }
}
