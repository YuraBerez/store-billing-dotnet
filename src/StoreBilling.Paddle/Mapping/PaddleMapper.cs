using System.Globalization;
using System.Text.Json;

namespace StoreBilling.Paddle;

/// <summary>Maps raw Paddle objects to the store-neutral snapshots. It makes no call.</summary>
public static class PaddleMapper
{
    // The 33 payment currencies of Paddle and their decimals, from "Supported currencies" in the Paddle docs
    // (checked 2026-12-24): CLP, JPY, KRW and VND have 0 decimals, all others 2. Another currency gives no price.
    private static readonly Dictionary<string, int> decimals = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ARS"] = 2,
        ["AUD"] = 2,
        ["BRL"] = 2,
        ["CAD"] = 2,
        ["CHF"] = 2,
        ["CLP"] = 0,
        ["CNY"] = 2,
        ["COP"] = 2,
        ["CZK"] = 2,
        ["DKK"] = 2,
        ["EUR"] = 2,
        ["GBP"] = 2,
        ["HKD"] = 2,
        ["HUF"] = 2,
        ["ILS"] = 2,
        ["INR"] = 2,
        ["JPY"] = 0,
        ["KRW"] = 0,
        ["MXN"] = 2,
        ["NOK"] = 2,
        ["NZD"] = 2,
        ["PEN"] = 2,
        ["PLN"] = 2,
        ["RUB"] = 2,
        ["SEK"] = 2,
        ["SGD"] = 2,
        ["THB"] = 2,
        ["TRY"] = 2,
        ["TWD"] = 2,
        ["UAH"] = 2,
        ["USD"] = 2,
        ["VND"] = 0,
        ["ZAR"] = 2,
    };

    /// <summary>How a canceled subscription ended, from its adjustments.</summary>
    public enum EndKind
    {
        /// <summary>No refund or chargeback of the last transaction.</summary>
        None,

        /// <summary>The last transaction was refunded in full.</summary>
        Refunded,

        /// <summary>The last transaction was charged back in full.</summary>
        ChargedBack,
    }

    /// <summary>Maps a subscription. <c>past_due</c> is <see cref="SubscriptionStatus.OnHold"/>: Paddle has no grace period, so the host decides its own policy.</summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="environment">The environment of the registration.</param>
    /// <param name="accountToken">The account token from <c>custom_data</c>, or <see langword="null"/>.</param>
    /// <param name="end">How a canceled subscription ended.</param>
    /// <param name="latestTransactionId">The latest completed transaction, or <see langword="null"/>.</param>
    public static SubscriptionSnapshot ToSubscription(
        PaddleSubscription subscription,
        StoreEnvironment environment,
        string? accountToken,
        EndKind end = EndKind.None,
        string? latestTransactionId = null)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (string.IsNullOrEmpty(subscription.Id))
        {
            throw new ArgumentException("The subscription has no ID.", nameof(subscription));
        }

        var items = subscription.Items?.Where(i => i?.Price?.ProductId is { Length: > 0 }).ToArray() ?? [];
        var lineItems = items
            .Select(i => new LineItem
            {
                ProductId = i.Price!.ProductId!,
                PlanId = i.Price.Id,
                Quantity = Quantity(i.Quantity),
            })
            .ToArray();
        var trialing = subscription.Status == "trialing";
        var scheduledCancel = subscription.ScheduledChange?.Action == "cancel";
        var status = Status(subscription.Status, end);
        var expiresAt = ExpiresAt(subscription, items, scheduledCancel);
        // An active subscription without any end time must not read as unlimited access.
        if (status == SubscriptionStatus.Active && expiresAt is null)
        {
            status = SubscriptionStatus.Unknown;
        }

        var (price, currency) = SubscriptionPrice(items);
        return new SubscriptionSnapshot
        {
            Store = Store.Paddle,
            Environment = environment,
            SubscriptionId = subscription.Id,
            LatestTransactionId = latestTransactionId,
            ProductIds = lineItems.Select(i => i.ProductId).Distinct(StringComparer.Ordinal).ToArray(),
            LineItems = lineItems,
            Status = status,
            StartedAt = subscription.StartedAt,
            ExpiresAt = expiresAt,
            GracePeriodEndsAt = null,
            AutoRenews = subscription.Status is "active" or "trialing" or "past_due"
                && subscription.ScheduledChange?.Action is not ("cancel" or "pause"),
            OfferType = trialing ? OfferType.Introductory : OfferType.None,
            IsFreeTrial = trialing,
            Price = price,
            Currency = currency,
            AccountToken = accountToken,
            Ownership = Ownership.Purchased,
            RevocationReason = status == SubscriptionStatus.Revoked ? RevocationReason.Other : RevocationReason.None,
        };
    }

    /// <summary>Maps a one-time transaction.</summary>
    /// <param name="transaction">The transaction.</param>
    /// <param name="environment">The environment of the registration.</param>
    /// <param name="accountToken">The account token from <c>custom_data</c>, or <see langword="null"/>.</param>
    /// <param name="end">Whether the transaction was refunded or charged back in full.</param>
    public static PurchaseSnapshot ToPurchase(PaddleTransaction transaction, StoreEnvironment environment, string? accountToken, EndKind end = EndKind.None)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (string.IsNullOrEmpty(transaction.Id))
        {
            throw new ArgumentException("The transaction has no ID.", nameof(transaction));
        }

        return new PurchaseSnapshot
        {
            Store = Store.Paddle,
            Environment = environment,
            TransactionId = transaction.Id,
            LineItems = transaction.Items?
                .Where(i => i?.Price?.ProductId is { Length: > 0 })
                .Select(i => new LineItem { ProductId = i.Price!.ProductId!, PlanId = i.Price.Id, Quantity = Quantity(i.Quantity) })
                .ToArray() ?? [],
            State = PurchaseState(transaction.Status, end),
            PurchasedAt = transaction.Status == "completed" ? transaction.BilledAt ?? transaction.CreatedAt : null,
            AccountToken = accountToken,
            Ownership = Ownership.Purchased,
        };
    }

    /// <summary>Reads a string value of <c>custom_data</c>. A blank value or another JSON type is <see langword="null"/>.</summary>
    /// <param name="customData">The <c>custom_data</c>.</param>
    /// <param name="key">The key.</param>
    public static string? CustomDataValue(IReadOnlyDictionary<string, JsonElement>? customData, string key) =>
        customData is not null && customData.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()
            : null;

    /// <summary>The decimals of every currency that Paddle sells in, by code (upper case). Another currency is not here.</summary>
    internal static IReadOnlyDictionary<string, int> CurrencyDecimals => decimals;

    internal static decimal? ToMajorUnits(long amount, string currency) =>
        decimals.TryGetValue(currency, out var places) ? amount / (decimal)Math.Pow(10, places) : null;

    private static SubscriptionStatus Status(string? status, EndKind end) => status switch
    {
        "active" or "trialing" => SubscriptionStatus.Active,
        // No grace period in Paddle: a past due subscription gives no access.
        "past_due" => SubscriptionStatus.OnHold,
        "paused" => SubscriptionStatus.Paused,
        "canceled" => end switch
        {
            EndKind.Refunded => SubscriptionStatus.Refunded,
            EndKind.ChargedBack => SubscriptionStatus.Revoked,
            _ => SubscriptionStatus.Expired,
        },
        _ => SubscriptionStatus.Unknown,
    };

    private static PurchaseState PurchaseState(string? status, EndKind end) => status switch
    {
        "completed" => end == EndKind.None ? StoreBilling.PurchaseState.Purchased : StoreBilling.PurchaseState.Refunded,
        "draft" or "ready" or "billed" or "paid" or "past_due" => StoreBilling.PurchaseState.Pending,
        "canceled" => StoreBilling.PurchaseState.Canceled,
        _ => StoreBilling.PurchaseState.Unknown,
    };

    private static DateTimeOffset? ExpiresAt(PaddleSubscription subscription, PaddleSubscriptionItem[] items, bool scheduledCancel)
    {
        switch (subscription.Status)
        {
            case "canceled":
                // canceled_at is when the cancel was used; a scheduled cancel can end later. The status gives no access either way.
                return subscription.CanceledAt;
            case "paused":
                return subscription.PausedAt;
        }

        var periodEnd = subscription.CurrentBillingPeriod?.EndsAt
            ?? items.Select(i => i.TrialDates?.EndsAt).Max()
            ?? subscription.NextBilledAt;
        if (scheduledCancel && subscription.ScheduledChange?.EffectiveAt is { } effective && (periodEnd is null || effective < periodEnd))
        {
            return effective;
        }

        return periodEnd;
    }

    private static (decimal? Price, string? Currency) SubscriptionPrice(PaddleSubscriptionItem[] items)
    {
        if (items.Length != 1
            || items[0].Price?.UnitPrice is not { CurrencyCode: { Length: > 0 } currency, Amount: { } amount }
            || !long.TryParse(amount, NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
        {
            return (null, null);
        }

        // A currency that Paddle does not list gives no price: the exponent would be a guess.
        return ToMajorUnits(minor * Quantity(items[0].Quantity), currency) is { } price
            ? (price, currency.ToUpperInvariant())
            : (null, null);
    }

    private static int Quantity(long? quantity) => quantity is > 0 and <= int.MaxValue ? (int)quantity.Value : 1;
}
