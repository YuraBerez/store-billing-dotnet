using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.Stripe.Logging;

namespace StoreBilling.Stripe;

/// <summary>
/// Verifies Stripe subscriptions and one-time payments with the Stripe API and maps them to the
/// store-neutral snapshots.
/// </summary>
/// <remarks>
/// <para>
/// Proof tokens: <see cref="VerifySubscriptionAsync"/> takes a subscription ID (<c>sub_…</c>) or the
/// ID of a <c>mode=subscription</c> Checkout Session (<c>cs_…</c>); <see cref="VerifyPurchaseAsync"/>
/// takes a PaymentIntent ID (<c>pi_…</c>) or the ID of a <c>mode=payment</c> session. An empty
/// <see cref="PurchaseProof.ProductId"/> means no product check; else it must equal the product
/// (<c>prod_…</c>) or the price (<c>price_…</c>) of an item.
/// </para>
/// <para>
/// Account token: the metadata value under <see cref="StripeOptions.AccountTokenMetadataKey"/> of the
/// subscription or the PaymentIntent; else the <c>client_reference_id</c> of the Checkout Session.
/// The metadata wins over a different <c>client_reference_id</c> (the host sets it server-side; a
/// Payment Link URL can set <c>client_reference_id</c> on the client).
/// </para>
/// <para>
/// <see cref="SubscriptionSnapshot.ObservedAt"/> and <see cref="PurchaseSnapshot.ObservedAt"/> are the
/// clock time just before the request that returned the state. Stripe has no acknowledgement:
/// <see cref="AcknowledgeAsync"/> does nothing. The verifier holds no state of its own.
/// </para>
/// </remarks>
public sealed class StripeVerifier : IStoreVerifier
{
    private readonly StripeApiClient client;
    private readonly StripeOptions options;
    private readonly bool? livemode;
    private readonly ILogger logger;

    /// <summary>Creates the verifier.</summary>
    /// <param name="client">The Stripe API client.</param>
    /// <param name="options">The Stripe options.</param>
    /// <param name="logger">The logger.</param>
    public StripeVerifier(StripeApiClient client, IOptions<StripeOptions> options, ILogger<StripeVerifier> logger)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        this.client = client;
        this.options = options.Value;
        livemode = StripeWebhookVerifier.KeyMode(this.options.SecretKey);
        this.logger = logger;
    }

    /// <inheritdoc />
    public Store Store => Store.Stripe;

    /// <summary>Verifies a subscription by its ID or by the ID of the Checkout Session that created it.</summary>
    /// <param name="proof">The proof. <see cref="PurchaseProof.Token"/> is <c>sub_…</c> or <c>cs_…</c>.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The current state of the subscription.</returns>
    /// <exception cref="SignatureVerificationException">
    /// The token is not a subscription or a session ID, or the session is not a subscription session
    /// (<see cref="VerificationFailure.MalformedData"/>); the object mode differs from the key mode
    /// (<see cref="VerificationFailure.EnvironmentNotAccepted"/>); no item has the product of the proof
    /// (<see cref="VerificationFailure.ProductMismatch"/>).
    /// </exception>
    /// <exception cref="StoreApiException">
    /// An API call failed, for example 404 <c>resource_missing</c>. A session that has no subscription
    /// yet gives a non-transient error with <see cref="StoreApiException.ErrorCode"/> <c>session_incomplete</c>.
    /// </exception>
    /// <exception cref="StoreConfigurationException">The proof is not for Stripe, or the key is not set.</exception>
    public async Task<SubscriptionSnapshot> VerifySubscriptionAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        var token = CheckProof(proof, "sub_");
        StripeCheckoutSession? session = null;
        var subscriptionId = token;
        if (IsSession(token))
        {
            session = await client.GetCheckoutSessionAsync(token, ct).ConfigureAwait(false);
            CheckSessionMode(session, "subscription");
            subscriptionId = session.Subscription
                ?? throw new StoreApiException(Store.Stripe, "The Checkout Session has no subscription yet.", isTransient: false, errorCode: "session_incomplete");
        }

        var observedAt = client.TimeProvider.GetUtcNow();
        var subscription = await client.GetSubscriptionAsync(subscriptionId, ct).ConfigureAwait(false);
        CheckEnvironment(subscription.Livemode);
        subscription = await WithAllItemsAsync(subscription, ct).ConfigureAwait(false);
        CheckProduct(subscription.Items?.Data?.Select(i => i?.Price), proof.ProductId);
        var accountToken = await AccountTokenAsync(subscription.Metadata, subscription.Id, session, sessionResolved: session is not null, ct).ConfigureAwait(false);
        return StripeMapper.ToSubscription(subscription, accountToken) with { ObservedAt = observedAt };
    }

    /// <summary>Verifies a one-time payment by its PaymentIntent ID or by the ID of its Checkout Session.</summary>
    /// <param name="proof">The proof. <see cref="PurchaseProof.Token"/> is <c>pi_…</c> or <c>cs_…</c>.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The payment. A lost dispute or a full refund gives <see cref="PurchaseState.Refunded"/>.</returns>
    /// <exception cref="SignatureVerificationException">
    /// The token is not a PaymentIntent or a session ID, or the session is not a payment session
    /// (<see cref="VerificationFailure.MalformedData"/>); the object mode differs from the key mode
    /// (<see cref="VerificationFailure.EnvironmentNotAccepted"/>); no item has the product of the proof
    /// (<see cref="VerificationFailure.ProductMismatch"/>).
    /// </exception>
    /// <exception cref="StoreApiException">An API call failed.</exception>
    /// <exception cref="StoreConfigurationException">The proof is not for Stripe, or the key is not set.</exception>
    public async Task<PurchaseSnapshot> VerifyPurchaseAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        var token = CheckProof(proof, "pi_");
        StripeCheckoutSession? session = null;
        var paymentIntentId = token;
        if (IsSession(token))
        {
            var sessionObservedAt = client.TimeProvider.GetUtcNow();
            session = await client.GetCheckoutSessionAsync(token, ct).ConfigureAwait(false);
            CheckSessionMode(session, "payment");
            session = await WithAllLineItemsAsync(session, ct).ConfigureAwait(false);
            if (session.PaymentIntent is null)
            {
                // Nothing to pay (for example a 100 % discount): the session is the only state.
                CheckEnvironment(session.Livemode);
                CheckProduct(session.LineItems?.Data?.Select(i => i?.Price), proof.ProductId);
                return StripeMapper.ToPurchase(null, session, null, Nonempty(session.ClientReferenceId)) with { ObservedAt = sessionObservedAt };
            }

            paymentIntentId = session.PaymentIntent;
        }

        var observedAt = client.TimeProvider.GetUtcNow();
        var paymentIntent = await client.GetPaymentIntentAsync(paymentIntentId, ct).ConfigureAwait(false);
        CheckEnvironment(paymentIntent.Livemode);
        var disputes = paymentIntent.LatestCharge?.Disputed == true
            ? await client.ListDisputesAsync(paymentIntentId, ct).ConfigureAwait(false)
            : null;

        // A pi_ proof reads the session only when the PaymentIntent lacks the product or the account token.
        var sessionResolved = session is not null;
        if (!sessionResolved && (MetadataValue(paymentIntent.Metadata, StripeMapper.ProductIdMetadataKey) is null
            || MetadataValue(paymentIntent.Metadata, options.AccountTokenMetadataKey) is null))
        {
            session = await client.FindCheckoutSessionAsync(paymentIntentId, ct).ConfigureAwait(false);
            session = session is null ? null : await WithAllLineItemsAsync(session, ct).ConfigureAwait(false);
            sessionResolved = true;
        }

        var accountToken = await AccountTokenAsync(paymentIntent.Metadata, paymentIntent.Id, session, sessionResolved, ct).ConfigureAwait(false);
        var snapshot = StripeMapper.ToPurchase(paymentIntent, session, disputes, accountToken) with { ObservedAt = observedAt };
        CheckProduct(snapshot.LineItems, proof.ProductId);
        return snapshot;
    }

    /// <summary>Does nothing: Stripe has no acknowledgement.</summary>
    /// <param name="proof">The proof.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="StoreConfigurationException">The proof is not for Stripe.</exception>
    public Task AcknowledgeAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(proof);
        CheckStore(proof);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Lists subscriptions for reconciliation, 100 per request, and yields a snapshot for each one.
    /// <see cref="SubscriptionSnapshot.ObservedAt"/> is the time before the page request. A subscription
    /// without the account token in its metadata costs one more request (the Checkout Session lookup),
    /// so set the metadata when you create the session.
    /// </summary>
    /// <param name="query">The filters.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The snapshots.</returns>
    /// <exception cref="ArgumentException">A filter is not valid.</exception>
    /// <exception cref="StoreApiException">An API call failed.</exception>
    /// <exception cref="StoreConfigurationException">The key is not set.</exception>
    public async IAsyncEnumerable<SubscriptionSnapshot> ListSubscriptionsAsync(
        StripeSubscriptionQuery query,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        string? startingAfter = null;
        while (true)
        {
            var observedAt = client.TimeProvider.GetUtcNow();
            var page = await client.ListSubscriptionsAsync(query, startingAfter, ct).ConfigureAwait(false);
            var subscriptions = page.Data?.Where(s => !string.IsNullOrEmpty(s?.Id)).ToArray() ?? [];
            foreach (var listed in subscriptions)
            {
                var subscription = await WithAllItemsAsync(listed, ct).ConfigureAwait(false);
                var accountToken = await AccountTokenAsync(subscription.Metadata, subscription.Id, null, sessionResolved: false, ct).ConfigureAwait(false);
                yield return StripeMapper.ToSubscription(subscription, accountToken) with { ObservedAt = observedAt };
            }

            if (page.HasMore != true || subscriptions.Length == 0)
            {
                yield break;
            }

            startingAfter = subscriptions[^1].Id;
        }
    }

    /// <summary>
    /// The account token: the metadata value, else the <c>client_reference_id</c> of the session (the one
    /// already read, or one lookup by the object ID when <paramref name="sessionResolved"/> is false). A
    /// conflict with a session already read is logged; no request is made only to look for a conflict.
    /// </summary>
    private async Task<string?> AccountTokenAsync(
        IReadOnlyDictionary<string, string>? metadata,
        string? objectId,
        StripeCheckoutSession? session,
        bool sessionResolved,
        CancellationToken ct)
    {
        var fromMetadata = MetadataValue(metadata, options.AccountTokenMetadataKey);
        if (fromMetadata is not null)
        {
            if (Nonempty(session?.ClientReferenceId) is { } reference && !string.Equals(reference, fromMetadata, StringComparison.Ordinal))
            {
                StripeLog.AccountTokenConflict(logger);
            }

            return fromMetadata;
        }

        if (!sessionResolved && !string.IsNullOrEmpty(objectId))
        {
            session = await client.FindCheckoutSessionAsync(objectId, ct).ConfigureAwait(false);
        }

        var fromSession = Nonempty(session?.ClientReferenceId);
        if (fromSession is not null)
        {
            StripeLog.AccountTokenFromSession(logger);
        }

        return fromSession;
    }

    /// <summary>
    /// Reads the line items after the first page when the session's <c>line_items</c> has more
    /// (<c>has_more</c>), so the product check and the mapping see every item.
    /// </summary>
    private async Task<StripeCheckoutSession> WithAllLineItemsAsync(StripeCheckoutSession session, CancellationToken ct)
    {
        if (session.LineItems is not { HasMore: true } first || session.Id is null)
        {
            return session;
        }

        var items = await AllPagesAsync(
            first,
            i => i.Id,
            after => client.ListCheckoutSessionLineItemsAsync(session.Id, after, ct)).ConfigureAwait(false);
        return session with { LineItems = new StripeList<StripeLineItem> { Data = items, HasMore = false } };
    }

    /// <summary>Reads the subscription items after the first page when <c>items</c> has more (<c>has_more</c>).</summary>
    private async Task<StripeSubscription> WithAllItemsAsync(StripeSubscription subscription, CancellationToken ct)
    {
        if (subscription.Items is not { HasMore: true } first || subscription.Id is null)
        {
            return subscription;
        }

        var items = await AllPagesAsync(
            first,
            i => i.Id,
            after => client.ListSubscriptionItemsAsync(subscription.Id, after, ct)).ConfigureAwait(false);
        return subscription with { Items = new StripeList<StripeSubscriptionItem> { Data = items, HasMore = false } };
    }

    /// <summary>
    /// The items of the first page, then each next page after the last item ID, until a page has no
    /// more, is empty, or its last item has no ID.
    /// </summary>
    private static async Task<IReadOnlyList<T>> AllPagesAsync<T>(StripeList<T> first, Func<T, string?> id, Func<string, Task<StripeList<T>>> next)
        where T : class
    {
        var all = first.Data?.Where(i => i is not null).ToList() ?? [];
        var page = first;
        while (page.HasMore == true && all.Count > 0 && id(all[^1]) is { } after)
        {
            page = await next(after).ConfigureAwait(false);
            var data = page.Data?.Where(i => i is not null).ToArray() ?? [];
            if (data.Length == 0)
            {
                break;
            }

            all.AddRange(data);
        }

        return all;
    }

    private static string? MetadataValue(IReadOnlyDictionary<string, string>? metadata, string key) =>
        metadata is not null && metadata.TryGetValue(key, out var value) ? Nonempty(value) : null;

    private static string? Nonempty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static bool IsSession(string token) => token.StartsWith("cs_", StringComparison.Ordinal);

    private static void CheckStore(PurchaseProof proof)
    {
        if (proof.Store != Store.Stripe)
        {
            throw new StoreConfigurationException($"The Stripe verifier cannot verify a proof for store {proof.Store}.");
        }
    }

    /// <summary>Checks the store and the token shape before any API call.</summary>
    private static string CheckProof(PurchaseProof proof, string objectPrefix)
    {
        ArgumentNullException.ThrowIfNull(proof);
        CheckStore(proof);
        var token = proof.Token;
        if (!StripeIds.IsValid(token) || !(token.StartsWith(objectPrefix, StringComparison.Ordinal) || IsSession(token)))
        {
            throw new SignatureVerificationException(
                VerificationFailure.MalformedData, $"The proof token must be a {objectPrefix} or a cs_ Stripe ID.");
        }

        return token;
    }

    private static void CheckSessionMode(StripeCheckoutSession session, string mode)
    {
        if (session.Mode != mode)
        {
            throw new SignatureVerificationException(
                VerificationFailure.MalformedData, $"The Checkout Session is not a {mode} session.");
        }
    }

    private static void CheckProduct(IEnumerable<StripePrice?>? prices, string? productId)
    {
        if (string.IsNullOrEmpty(productId))
        {
            return;
        }

        if (prices?.Any(p => p is not null && (p.Product == productId || p.Id == productId)) != true)
        {
            throw ProductMismatch();
        }
    }

    private static void CheckProduct(IReadOnlyList<LineItem> items, string? productId)
    {
        if (!string.IsNullOrEmpty(productId) && !items.Any(i => i.ProductId == productId || i.PlanId == productId))
        {
            throw ProductMismatch();
        }
    }

    private static SignatureVerificationException ProductMismatch() =>
        new(VerificationFailure.ProductMismatch, "No item has the product or the price of the proof.");

    private void CheckEnvironment(bool? objectLivemode)
    {
        if (objectLivemode is null || objectLivemode != livemode)
        {
            throw new SignatureVerificationException(
                VerificationFailure.EnvironmentNotAccepted, "The mode of the Stripe object differs from the mode of the key.");
        }
    }
}
