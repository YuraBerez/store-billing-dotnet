namespace StoreBilling.Stripe;

/// <summary>Maps raw Stripe objects to the store-neutral snapshots. Pure: no I/O, no clock.</summary>
/// <remarks><see cref="SubscriptionSnapshot.ObservedAt"/> and <see cref="PurchaseSnapshot.ObservedAt"/> stay <see langword="null"/>; the caller sets them.</remarks>
public static class StripeMapper
{
    /// <summary>The metadata key of the product ID on a PaymentIntent without a Checkout Session.</summary>
    public const string ProductIdMetadataKey = "product_id";

    /// <summary>The metadata key of the price ID on a PaymentIntent without a Checkout Session.</summary>
    public const string PriceIdMetadataKey = "price_id";

    // https://docs.stripe.com/currencies#zero-decimal (checked 2026-12-04). UGX is on that list, but
    // the API still takes it as a two-decimal value ("special cases"), like ISK, so it is left out here.
    private static readonly HashSet<string> zeroDecimal = new(StringComparer.OrdinalIgnoreCase)
    {
        "bif", "clp", "djf", "gnf", "jpy", "kmf", "krw", "mga", "pyg", "rwf", "vnd", "vuv", "xaf", "xof", "xpf",
    };

    // Stripe says it supports three-decimal currencies but its page does not list them; these are the
    // ISO 4217 three-decimal currencies that Stripe can charge in.
    private static readonly HashSet<string> threeDecimal = new(StringComparer.OrdinalIgnoreCase)
    {
        "bhd", "jod", "kwd", "omr", "tnd",
    };

    /// <summary>
    /// Maps a subscription (read with <c>expand[]=latest_invoice</c>) to a snapshot.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Status: <c>incomplete</c> → <see cref="SubscriptionStatus.Pending"/>; <c>trialing</c> and
    /// <c>active</c> → <see cref="SubscriptionStatus.Active"/>; <c>past_due</c> →
    /// <see cref="SubscriptionStatus.GracePeriod"/> until the latest invoice's
    /// <c>next_payment_attempt</c> while Stripe has a retry planned, else
    /// <see cref="SubscriptionStatus.OnHold"/> (always for <c>collection_method = send_invoice</c>);
    /// <c>unpaid</c> → <see cref="SubscriptionStatus.OnHold"/>; <c>paused</c> →
    /// <see cref="SubscriptionStatus.Paused"/>; <c>canceled</c> and <c>incomplete_expired</c> →
    /// <see cref="SubscriptionStatus.Expired"/>; any other value → <see cref="SubscriptionStatus.Unknown"/>.
    /// <c>pause_collection</c> does not change the status, so such a subscription stays Active.
    /// </para>
    /// <para>
    /// Each item gives a <see cref="LineItem"/>: the product as <see cref="LineItem.ProductId"/>, the
    /// price as <see cref="LineItem.PlanId"/> and the item period end as <see cref="LineItem.ExpiresAt"/>.
    /// </para>
    /// </remarks>
    /// <param name="subscription">The subscription.</param>
    /// <param name="accountToken">The account token (from the metadata or the Checkout Session), or <see langword="null"/>.</param>
    /// <returns>The snapshot.</returns>
    /// <exception cref="ArgumentException">The subscription has no ID.</exception>
    public static SubscriptionSnapshot ToSubscription(StripeSubscription subscription, string? accountToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (string.IsNullOrEmpty(subscription.Id))
        {
            throw new ArgumentException("The subscription has no ID.", nameof(subscription));
        }

        var items = subscription.Items?.Data?.Where(i => i?.Price?.Product is { Length: > 0 }).ToArray() ?? [];
        var lineItems = items
            .Select(i => new LineItem
            {
                ProductId = i.Price!.Product!,
                PlanId = i.Price.Id,
                Quantity = Quantity(i.Quantity),
                ExpiresAt = Time(i.CurrentPeriodEnd),
            })
            .ToArray();

        var status = Status(subscription);
        var terminal = subscription.Status is "canceled" or "incomplete_expired";
        var (price, currency) = SubscriptionPrice(items);

        return new SubscriptionSnapshot
        {
            Store = Store.Stripe,
            Environment = Environment(subscription.Livemode),
            SubscriptionId = subscription.Id,
            LatestTransactionId = subscription.LatestInvoice?.Id,
            LinkedPurchaseToken = null,
            ProductIds = lineItems.Select(i => i.ProductId).Distinct(StringComparer.Ordinal).ToArray(),
            LineItems = lineItems,
            Status = status,
            StartedAt = Time(subscription.StartDate),
            ExpiresAt = ExpiresAt(subscription, lineItems),
            GracePeriodEndsAt = status == SubscriptionStatus.GracePeriod ? Time(subscription.LatestInvoice?.NextPaymentAttempt) : null,
            AutoRenews = !(terminal || subscription.CancelAtPeriodEnd == true || subscription.CancelAt is not null),
            RenewalProductId = null,
            OfferType = subscription.Status == "trialing" ? OfferType.Introductory
                : subscription.Discounts is { Count: > 0 } ? OfferType.Promotional
                : OfferType.None,
            IsFreeTrial = subscription.Status == "trialing",
            Price = price,
            Currency = currency,
            AccountToken = accountToken,
            Ownership = Ownership.Purchased,
            IsAcknowledged = true,
            RevocationReason = RevocationReason.None,
        };
    }

    /// <summary>
    /// Maps a one-time payment to a snapshot: a PaymentIntent (read with <c>expand[]=latest_charge</c>),
    /// its Checkout Session if any, and its disputes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="PurchaseSnapshot.TransactionId"/> is the PaymentIntent ID (<c>pi_…</c>); only a
    /// session without a PaymentIntent (nothing to pay) uses the session ID.
    /// <see cref="PurchaseSnapshot.PurchaseToken"/> is <see langword="null"/>. The line items come from the
    /// session, else from the PaymentIntent metadata <see cref="ProductIdMetadataKey"/> and
    /// <see cref="PriceIdMetadataKey"/>.
    /// </para>
    /// <para>
    /// State: <c>requires_*</c> and <c>processing</c> → <see cref="PurchaseState.Pending"/>;
    /// <c>canceled</c> → <see cref="PurchaseState.Canceled"/>; <c>succeeded</c> →
    /// <see cref="PurchaseState.Purchased"/>, or <see cref="PurchaseState.Refunded"/> when the charge is
    /// fully refunded or a dispute is lost. A partial refund and an open dispute stay Purchased.
    /// </para>
    /// </remarks>
    /// <param name="paymentIntent">The PaymentIntent, or <see langword="null"/> for a session without one.</param>
    /// <param name="session">The Checkout Session, or <see langword="null"/>.</param>
    /// <param name="disputes">The disputes of the PaymentIntent, or <see langword="null"/> when it has none.</param>
    /// <param name="accountToken">The account token, or <see langword="null"/>.</param>
    /// <returns>The snapshot.</returns>
    /// <exception cref="ArgumentException">Both the PaymentIntent and the session are missing or have no ID.</exception>
    public static PurchaseSnapshot ToPurchase(
        StripePaymentIntent? paymentIntent,
        StripeCheckoutSession? session,
        IReadOnlyList<StripeDispute>? disputes,
        string? accountToken)
    {
        var transactionId = paymentIntent?.Id is { Length: > 0 } piId ? piId
            : session?.Id is { Length: > 0 } sessionId ? sessionId
            : throw new ArgumentException("The payment has no PaymentIntent ID and no session ID.", nameof(paymentIntent));

        var state = paymentIntent is null ? SessionState(session!) : PaymentState(paymentIntent, disputes);
        return new PurchaseSnapshot
        {
            Store = Store.Stripe,
            Environment = Environment(paymentIntent is null ? session!.Livemode : paymentIntent.Livemode),
            TransactionId = transactionId,
            PurchaseToken = null,
            LineItems = PurchaseLineItems(paymentIntent, session),
            State = state,
            PurchasedAt = paymentIntent?.Status == "succeeded" ? Time(paymentIntent.LatestCharge?.Created) : null,
            AccountToken = accountToken,
            Ownership = Ownership.Purchased,
            IsAcknowledged = true,
        };
    }

    /// <summary>Converts an amount in the minor unit to the major unit, with Stripe's zero-decimal and special currencies.</summary>
    internal static decimal ToMajorUnits(long amount, string currency) =>
        zeroDecimal.Contains(currency) ? amount
        : threeDecimal.Contains(currency) ? amount / 1000m
        : amount / 100m;

    private static SubscriptionStatus Status(StripeSubscription subscription) => subscription.Status switch
    {
        "incomplete" => SubscriptionStatus.Pending,
        "incomplete_expired" or "canceled" => SubscriptionStatus.Expired,
        "trialing" or "active" => SubscriptionStatus.Active,
        "past_due" => subscription.CollectionMethod != "send_invoice"
            && subscription.LatestInvoice?.CollectionMethod != "send_invoice"
            && subscription.LatestInvoice?.NextPaymentAttempt is not null
                ? SubscriptionStatus.GracePeriod
                : SubscriptionStatus.OnHold,
        "unpaid" => SubscriptionStatus.OnHold,
        "paused" => SubscriptionStatus.Paused,
        _ => SubscriptionStatus.Unknown,
    };

    private static DateTimeOffset? ExpiresAt(StripeSubscription subscription, LineItem[] items)
    {
        if (Time(subscription.EndedAt) is { } ended)
        {
            return ended;
        }

        var periodEnd = items.Select(i => i.ExpiresAt).Max();
        if (subscription.Status == "trialing" && Time(subscription.TrialEnd) is { } trialEnd && (periodEnd is null || trialEnd > periodEnd))
        {
            return trialEnd;
        }

        return periodEnd;
    }

    private static (decimal? Price, string? Currency) SubscriptionPrice(StripeSubscriptionItem[] items)
    {
        if (items.Length != 1 || items[0].Price is not { UnitAmount: { } unit, Currency: { Length: > 0 } currency })
        {
            return (null, null);
        }

        return (ToMajorUnits(unit * Quantity(items[0].Quantity), currency), currency.ToUpperInvariant());
    }

    private static PurchaseState PaymentState(StripePaymentIntent paymentIntent, IReadOnlyList<StripeDispute>? disputes)
    {
        switch (paymentIntent.Status)
        {
            case "requires_payment_method" or "requires_confirmation" or "requires_action" or "requires_capture" or "processing":
                return PurchaseState.Pending;
            case "canceled":
                return PurchaseState.Canceled;
            case "succeeded":
                var charge = paymentIntent.LatestCharge;
                var fullyRefunded = charge is not null
                    && (charge.Refunded == true || (charge.Amount is > 0 && charge.AmountRefunded >= charge.Amount));
                var disputeLost = disputes?.Any(d => d?.Status == "lost") == true;
                return fullyRefunded || disputeLost ? PurchaseState.Refunded : PurchaseState.Purchased;
            default:
                return PurchaseState.Unknown;
        }
    }

    private static PurchaseState SessionState(StripeCheckoutSession session) => (session.Status, session.PaymentStatus) switch
    {
        ("complete", "paid" or "no_payment_required") => PurchaseState.Purchased,
        ("open", _) or ("complete", "unpaid") => PurchaseState.Pending,
        ("expired", _) => PurchaseState.Canceled,
        _ => PurchaseState.Unknown,
    };

    private static LineItem[] PurchaseLineItems(StripePaymentIntent? paymentIntent, StripeCheckoutSession? session)
    {
        var fromSession = session?.LineItems?.Data?
            .Where(i => i?.Price?.Product is { Length: > 0 })
            .Select(i => new LineItem { ProductId = i.Price!.Product!, PlanId = i.Price.Id, Quantity = Quantity(i.Quantity) })
            .ToArray();
        if (fromSession is { Length: > 0 })
        {
            return fromSession;
        }

        var metadata = paymentIntent?.Metadata;
        if (metadata is not null && metadata.TryGetValue(ProductIdMetadataKey, out var productId) && !string.IsNullOrEmpty(productId))
        {
            return [new LineItem { ProductId = productId, PlanId = metadata.TryGetValue(PriceIdMetadataKey, out var priceId) && !string.IsNullOrEmpty(priceId) ? priceId : null }];
        }

        return [];
    }

    private static int Quantity(long? quantity) => quantity is > 0 and <= int.MaxValue ? (int)quantity.Value : 1;

    private static StoreEnvironment Environment(bool? livemode) => livemode == true ? StoreEnvironment.Production : StoreEnvironment.Sandbox;

    private static DateTimeOffset? Time(long? unixSeconds) =>
        unixSeconds is >= 0 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(unixSeconds.Value) : null;
}
