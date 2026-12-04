using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.AppStore.Logging;

namespace StoreBilling.AppStore;

/// <summary>
/// Verifies App Store proofs with signed data and the App Store Server API, and maps them to the
/// store-neutral snapshots.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="PurchaseProof.Token"/> is a signed transaction (JWS) or a transaction ID. For a JWS,
/// the verifier verifies it and calls the API only in its environment. For a transaction ID, it
/// calls Production first and Sandbox only when Production answers 404 with error code
/// <c>4040010</c> (transaction not found) and Sandbox is accepted.
/// </para>
/// <para>
/// <see cref="VerifySubscriptionAsync"/> does not compare <see cref="PurchaseProof.ProductId"/>
/// with the store data: the client sends that value. Grant access from
/// <see cref="SubscriptionSnapshot.ProductIds"/>. <see cref="VerifyPurchaseAsync"/> accepts only
/// non-consumable products and requires the product ID of the proof.
/// </para>
/// <para>The API credentials are required. The verifier holds no state of its own.</para>
/// </remarks>
public sealed class AppStoreVerifier : IStoreVerifier
{
    private const string NotFound = "4040010";
    private const string NonConsumable = "Non-Consumable";

    private readonly SignedDataVerifier verifier;
    private readonly AppStoreServerApiClient client;
    private readonly AppStoreOptions options;
    private readonly ILogger logger;

    /// <summary>Creates the verifier.</summary>
    /// <param name="verifier">The signed data verifier.</param>
    /// <param name="client">The App Store Server API client.</param>
    /// <param name="options">The App Store options.</param>
    /// <param name="logger">The logger.</param>
    public AppStoreVerifier(
        SignedDataVerifier verifier,
        AppStoreServerApiClient client,
        IOptions<AppStoreOptions> options,
        ILogger<AppStoreVerifier> logger)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        this.verifier = verifier;
        this.client = client;
        this.options = options.Value;
        this.logger = logger;
    }

    /// <inheritdoc />
    public Store Store => Store.AppStore;

    /// <summary>
    /// Verifies a subscription proof. The token can be any transaction of the subscription, also a
    /// renewal. The snapshot comes from Get All Subscription Statuses.
    /// </summary>
    /// <param name="proof">The proof. <see cref="PurchaseProof.ProductId"/> is not checked.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The current state of the subscription.</returns>
    /// <exception cref="SignatureVerificationException">Signed data failed a check.</exception>
    /// <exception cref="StoreApiException">An API call failed, or the subscription is not in the response (404).</exception>
    /// <exception cref="StoreConfigurationException">The proof is not for the App Store, or the API credentials are not set.</exception>
    public async Task<SubscriptionSnapshot> VerifySubscriptionAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        CheckProof(proof);
        var (environment, transaction) = await ResolveTransactionAsync(proof.Token, ct).ConfigureAwait(false);
        var originalTransactionId = transaction.OriginalTransactionId
            ?? throw new SignatureVerificationException(VerificationFailure.MalformedData, "The transaction has no originalTransactionId.");

        // Read before the call: a lower bound of the time Apple built the state (ADR-0006).
        var observedAt = client.TimeProvider.GetUtcNow();
        var statuses = await client.GetAllSubscriptionStatusesAsync(environment, originalTransactionId, ct).ConfigureAwait(false);
        var item = statuses.Data
            .SelectMany(group => group.LastTransactions)
            .FirstOrDefault(last => last.OriginalTransactionId == originalTransactionId);
        if (item is not { SignedTransactionInfo: { } signedLatest })
        {
            throw new StoreApiException(
                Store.AppStore,
                "The subscription is not in the App Store subscription statuses.",
                isTransient: false,
                statusCode: 404);
        }

        var latest = await verifier.VerifyTransactionAsync(signedLatest, ct).ConfigureAwait(false);
        CheckPair(latest.OriginalTransactionId, latest.Environment, originalTransactionId, transaction.Environment);
        JwsRenewalInfo? renewal = null;
        if (item.SignedRenewalInfo is not null)
        {
            renewal = await verifier.VerifyRenewalInfoAsync(item.SignedRenewalInfo, ct).ConfigureAwait(false);
            CheckPair(renewal.OriginalTransactionId, renewal.Environment, originalTransactionId, latest.Environment);
        }

        return AppStoreMapper.ToSubscriptionSnapshot(latest, renewal, item.Status) with { ObservedAt = observedAt };
    }

    /// <summary>
    /// Verifies a one-time purchase of a non-consumable product. The current state comes from Get
    /// Transaction Info, so a refund is visible.
    /// </summary>
    /// <param name="proof">The proof. The product ID must match the transaction.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The purchase.</returns>
    /// <exception cref="SignatureVerificationException">
    /// Signed data failed a check, or the transaction is not a non-consumable purchase of
    /// <see cref="PurchaseProof.ProductId"/> (<see cref="VerificationFailure.ProductMismatch"/>).
    /// </exception>
    /// <exception cref="StoreApiException">An API call failed.</exception>
    /// <exception cref="StoreConfigurationException">The proof is not for the App Store, or the API credentials are not set.</exception>
    public async Task<PurchaseSnapshot> VerifyPurchaseAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        CheckProof(proof);
        var observedAt = client.TimeProvider.GetUtcNow();
        var (_, transaction) = await ResolveTransactionAsync(proof.Token, ct).ConfigureAwait(false);
        if (!string.Equals(transaction.Type, NonConsumable, StringComparison.Ordinal))
        {
            throw new SignatureVerificationException(
                VerificationFailure.ProductMismatch, "The transaction is not a non-consumable purchase.");
        }

        if (!string.Equals(transaction.ProductId, proof.ProductId, StringComparison.Ordinal))
        {
            throw new SignatureVerificationException(
                VerificationFailure.ProductMismatch, "The product ID of the transaction does not match the proof.");
        }

        return AppStoreMapper.ToPurchaseSnapshot(transaction) with { ObservedAt = observedAt };
    }

    /// <summary>Does nothing: the App Store has no acknowledgement.</summary>
    /// <param name="proof">The proof.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="StoreConfigurationException">The proof is not for the App Store.</exception>
    public Task AcknowledgeAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        try
        {
            CheckProof(proof);
        }
        catch (StoreConfigurationException e)
        {
            return Task.FromException(e);
        }

        return Task.CompletedTask;
    }

    private static bool IsJws(string token) => token.Count(c => c == '.') == 2;

    private static void CheckPair(string? originalTransactionId, string? environment, string expectedOriginalTransactionId, string? expectedEnvironment)
    {
        if (!string.Equals(originalTransactionId, expectedOriginalTransactionId, StringComparison.Ordinal)
            || !string.Equals(environment, expectedEnvironment, StringComparison.Ordinal))
        {
            throw new SignatureVerificationException(
                VerificationFailure.AppIdentityMismatch,
                "The signed data does not belong to the same subscription and environment.");
        }
    }

    private static void CheckProof(PurchaseProof proof)
    {
        ArgumentNullException.ThrowIfNull(proof);
        if (proof.Store != Store.AppStore)
        {
            throw new StoreConfigurationException($"The App Store verifier cannot verify a proof for store {proof.Store}.");
        }

        if (string.IsNullOrWhiteSpace(proof.Token))
        {
            throw new ArgumentException("The proof has no token.", nameof(proof));
        }
    }

    /// <summary>
    /// Gets the current verified transaction for the token: from the environment of a JWS, or from
    /// Production, then Sandbox, for a transaction ID.
    /// </summary>
    private async Task<(StoreEnvironment Environment, JwsTransaction Transaction)> ResolveTransactionAsync(string token, CancellationToken ct)
    {
        string transactionId;
        List<StoreEnvironment> environments;
        if (IsJws(token))
        {
            var signed = await verifier.VerifyTransactionAsync(token, ct).ConfigureAwait(false);
            transactionId = signed.TransactionId
                ?? throw new SignatureVerificationException(VerificationFailure.MalformedData, "The transaction has no transactionId.");

            // The verifier accepts only Production and Sandbox.
            environments = [AppStoreMapper.ToEnvironment(signed.Environment) ?? StoreEnvironment.Production];
        }
        else
        {
            transactionId = token;
            environments = OrderedEnvironments();
        }

        for (var i = 0; ; i++)
        {
            var environment = environments[i];
            TransactionInfoResponse response;
            try
            {
                response = await client.GetTransactionInfoAsync(environment, transactionId, ct).ConfigureAwait(false);
            }
            catch (StoreApiException e) when (e.StatusCode == 404 && e.ErrorCode == NotFound && i + 1 < environments.Count)
            {
                AppStoreLog.SandboxFallback(logger);
                continue;
            }

            var transaction = await verifier.VerifyTransactionAsync(response.SignedTransactionInfo, ct).ConfigureAwait(false);
            if (AppStoreMapper.ToEnvironment(transaction.Environment) != environment)
            {
                throw new SignatureVerificationException(
                    VerificationFailure.AppIdentityMismatch, "The transaction does not come from the environment that was called.");
            }

            return (environment, transaction);
        }
    }

    private List<StoreEnvironment> OrderedEnvironments()
    {
        var result = new List<StoreEnvironment>(2);
        if (options.AcceptedEnvironments.Includes(StoreEnvironment.Production))
        {
            result.Add(StoreEnvironment.Production);
        }

        if (options.AcceptedEnvironments.Includes(StoreEnvironment.Sandbox))
        {
            result.Add(StoreEnvironment.Sandbox);
        }

        if (result.Count == 0)
        {
            throw new StoreConfigurationException("AppStoreOptions.AcceptedEnvironments is empty.");
        }

        return result;
    }
}
