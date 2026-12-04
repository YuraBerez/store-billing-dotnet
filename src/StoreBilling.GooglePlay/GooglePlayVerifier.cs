using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.GooglePlay.Logging;

namespace StoreBilling.GooglePlay;

/// <summary>
/// Verifies Google Play purchase tokens with the Google Play Developer API, maps them to the
/// store-neutral snapshots, and acknowledges purchases.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="VerifySubscriptionAsync"/> does not compare <see cref="PurchaseProof.ProductId"/> with
/// the store data: the client sends that value. Grant access from
/// <see cref="SubscriptionSnapshot.ProductIds"/>. <see cref="VerifyPurchaseAsync"/> requires the
/// product ID of the proof in the purchase.
/// </para>
/// <para>
/// Google refunds a purchase that is not acknowledged within three days. Acknowledge after you grant
/// access. Every acknowledge method reads the purchase first, so a second call does not send a
/// second acknowledgement. Use <see cref="AcknowledgeSubscriptionAsync"/> or
/// <see cref="AcknowledgePurchaseAsync"/> when you know the kind of purchase: they need one request
/// fewer than <see cref="AcknowledgeAsync"/>.
/// </para>
/// <para>The service account key is required. The verifier holds no state of its own.</para>
/// </remarks>
public sealed class GooglePlayVerifier : IStoreVerifier
{
    private const string PendingSubscription = "SUBSCRIPTION_STATE_PENDING";
    private const string PendingPurchase = "PENDING";
    private const string Acknowledged = "ACKNOWLEDGEMENT_STATE_ACKNOWLEDGED";

    private readonly PlayDeveloperApiClient client;
    private readonly GooglePlayOptions options;
    private readonly ILogger logger;

    /// <summary>Creates the verifier.</summary>
    /// <param name="client">The Google Play Developer API client.</param>
    /// <param name="options">The Google Play options.</param>
    /// <param name="logger">The logger.</param>
    public GooglePlayVerifier(PlayDeveloperApiClient client, IOptions<GooglePlayOptions> options, ILogger<GooglePlayVerifier> logger)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        this.client = client;
        this.options = options.Value;
        this.logger = logger;
    }

    /// <inheritdoc />
    public Store Store => Store.GooglePlay;

    /// <summary>
    /// Verifies a subscription purchase token with <c>purchases.subscriptionsv2.get</c>. A revoked or
    /// refunded subscription returns <see cref="SubscriptionStatus.Expired"/> with
    /// <see cref="RevocationReason.None"/>: the Google resource has no revoke flag. The notification
    /// parser reports revokes and refunds.
    /// </summary>
    /// <param name="proof">The proof. <see cref="PurchaseProof.Token"/> is the purchase token; <see cref="PurchaseProof.ProductId"/> is not checked.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The current state of the subscription.</returns>
    /// <exception cref="SignatureVerificationException">A test purchase when Sandbox is not accepted (<see cref="VerificationFailure.EnvironmentNotAccepted"/>).</exception>
    /// <exception cref="StoreApiException">The API call failed, for example 404 or 410 for an unknown or too old token.</exception>
    /// <exception cref="StoreConfigurationException">The proof is not for Google Play, or the service account key is not set.</exception>
    public async Task<SubscriptionSnapshot> VerifySubscriptionAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        CheckProof(proof);
        var observedAt = client.TimeProvider.GetUtcNow();
        var subscription = await client.GetSubscriptionAsync(proof.Token, ct).ConfigureAwait(false);
        var snapshot = GooglePlayMapper.ToSubscriptionSnapshot(proof.Token, subscription) with { ObservedAt = observedAt };
        CheckEnvironment(snapshot.Environment);
        return snapshot;
    }

    /// <summary>Verifies a one-time purchase token with <c>purchases.productsv2.getproductpurchasev2</c>.</summary>
    /// <param name="proof">The proof. The product ID must be an item of the purchase.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The purchase.</returns>
    /// <exception cref="SignatureVerificationException">
    /// The purchase has no item with the product ID of the proof (<see cref="VerificationFailure.ProductMismatch"/>),
    /// or it is a test purchase when Sandbox is not accepted (<see cref="VerificationFailure.EnvironmentNotAccepted"/>).
    /// </exception>
    /// <exception cref="StoreApiException">The API call failed.</exception>
    /// <exception cref="StoreConfigurationException">The proof is not for Google Play, or the service account key is not set.</exception>
    public async Task<PurchaseSnapshot> VerifyPurchaseAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        CheckProof(proof);
        var observedAt = client.TimeProvider.GetUtcNow();
        var purchase = await client.GetProductPurchaseAsync(proof.Token, ct).ConfigureAwait(false);
        CheckProduct(purchase, proof.ProductId);
        var snapshot = GooglePlayMapper.ToPurchaseSnapshot(proof.Token, purchase) with { ObservedAt = observedAt };
        CheckEnvironment(snapshot.Environment);
        return snapshot;
    }

    /// <summary>
    /// Acknowledges a purchase of either kind. The proof does not say if the token is a subscription
    /// or a one-time purchase, so the verifier reads it as a subscription first, and as a one-time
    /// purchase of <see cref="PurchaseProof.ProductId"/> when Google answers that request with a
    /// non-transient 4xx. A purchase that is already acknowledged is not acknowledged again.
    /// </summary>
    /// <param name="proof">The proof.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that completes when the purchase is acknowledged.</returns>
    /// <exception cref="InvalidOperationException">The purchase is pending (not paid yet); acknowledge it after the payment completes.</exception>
    /// <exception cref="SignatureVerificationException">The one-time purchase has no item with the product ID of the proof.</exception>
    /// <exception cref="StoreApiException">
    /// An API call failed. When both reads fail, this is the error of the one-time purchase read. A
    /// transient error of the subscription read stops the call.
    /// </exception>
    /// <exception cref="StoreConfigurationException">The proof is not for Google Play, or the service account key is not set.</exception>
    public async Task AcknowledgeAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        CheckProof(proof);
        SubscriptionPurchaseV2 subscription;
        try
        {
            subscription = await client.GetSubscriptionAsync(proof.Token, ct).ConfigureAwait(false);
        }
        catch (StoreApiException e) when (e is { IsTransient: false, StatusCode: >= 400 and < 500 })
        {
            GooglePlayLog.AcknowledgeProbeFallback(logger, e.StatusCode);
            await AcknowledgePurchaseAsync(proof.ProductId, proof.Token, ct).ConfigureAwait(false);
            return;
        }

        await AcknowledgeResolvedSubscriptionAsync(proof.Token, subscription, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Acknowledges a subscription purchase. The product ID comes from the subscription itself. A
    /// subscription that is already acknowledged is not acknowledged again.
    /// </summary>
    /// <param name="purchaseToken">The purchase token.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that completes when the subscription is acknowledged.</returns>
    /// <exception cref="ArgumentException">The token is empty or longer than 4 KiB.</exception>
    /// <exception cref="InvalidOperationException">The subscription is pending (not paid yet); acknowledge it after the payment completes.</exception>
    /// <exception cref="StoreApiException">An API call failed, or the subscription has no item.</exception>
    /// <exception cref="StoreConfigurationException">The service account key is not set.</exception>
    public async Task AcknowledgeSubscriptionAsync(string purchaseToken, CancellationToken ct = default)
    {
        var subscription = await client.GetSubscriptionAsync(purchaseToken, ct).ConfigureAwait(false);
        await AcknowledgeResolvedSubscriptionAsync(purchaseToken, subscription, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Acknowledges a one-time purchase. A purchase that is already acknowledged is not acknowledged
    /// again.
    /// </summary>
    /// <param name="productId">The product ID. It must be an item of the purchase.</param>
    /// <param name="purchaseToken">The purchase token.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that completes when the purchase is acknowledged.</returns>
    /// <exception cref="ArgumentException">An argument is empty or longer than 4 KiB.</exception>
    /// <exception cref="InvalidOperationException">The purchase is pending (not paid yet); acknowledge it after the payment completes.</exception>
    /// <exception cref="SignatureVerificationException">The purchase has no item with <paramref name="productId"/> (<see cref="VerificationFailure.ProductMismatch"/>).</exception>
    /// <exception cref="StoreApiException">An API call failed.</exception>
    /// <exception cref="StoreConfigurationException">The service account key is not set.</exception>
    public async Task AcknowledgePurchaseAsync(string productId, string purchaseToken, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(productId);
        var purchase = await client.GetProductPurchaseAsync(purchaseToken, ct).ConfigureAwait(false);
        CheckProduct(purchase, productId);
        if (IsAcknowledged(purchase.AcknowledgementState))
        {
            return;
        }

        if (string.Equals(purchase.PurchaseStateContext?.PurchaseState, PendingPurchase, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("A pending purchase cannot be acknowledged. Acknowledge it after the payment completes.");
        }

        await client.AcknowledgeProductPurchaseAsync(productId, purchaseToken, ct).ConfigureAwait(false);
    }

    private async Task AcknowledgeResolvedSubscriptionAsync(string purchaseToken, SubscriptionPurchaseV2 subscription, CancellationToken ct)
    {
        if (IsAcknowledged(subscription.AcknowledgementState))
        {
            return;
        }

        if (string.Equals(subscription.SubscriptionState, PendingSubscription, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("A pending subscription cannot be acknowledged. Acknowledge it after the payment completes.");
        }

        var productId = subscription.LineItems?.FirstOrDefault(i => !string.IsNullOrEmpty(i?.ProductId))?.ProductId
            ?? throw new StoreApiException(Store.GooglePlay, "The Google Play subscription has no item to acknowledge.", isTransient: false);
        await client.AcknowledgeSubscriptionAsync(productId, purchaseToken, ct).ConfigureAwait(false);
    }

    private static bool IsAcknowledged(string? state) => string.Equals(state, Acknowledged, StringComparison.Ordinal);

    private static void CheckProduct(ProductPurchaseV2 purchase, string productId)
    {
        if (purchase.ProductLineItem?.Any(i => string.Equals(i?.ProductId, productId, StringComparison.Ordinal)) != true)
        {
            throw new SignatureVerificationException(
                VerificationFailure.ProductMismatch, "The purchase has no item with the product ID of the proof.");
        }
    }

    private static void CheckProof(PurchaseProof proof)
    {
        ArgumentNullException.ThrowIfNull(proof);
        if (proof.Store != Store.GooglePlay)
        {
            throw new StoreConfigurationException($"The Google Play verifier cannot verify a proof for store {proof.Store}.");
        }

        if (string.IsNullOrWhiteSpace(proof.Token))
        {
            throw new ArgumentException("The proof has no token.", nameof(proof));
        }
    }

    private void CheckEnvironment(StoreEnvironment environment)
    {
        if (!options.AcceptedEnvironments.Includes(environment))
        {
            throw new SignatureVerificationException(
                VerificationFailure.EnvironmentNotAccepted, $"The {environment} environment is not accepted.");
        }
    }
}
