using System.Text.Json;

namespace StoreBilling.Paddle;

// Raw models for the fields that the library reads. They are tolerant: unknown fields are ignored and every
// field can be missing. Timestamps are RFC 3339; money amounts are strings of minor units.

/// <summary>One page of a Paddle list response.</summary>
/// <typeparam name="T">The entity type.</typeparam>
public sealed record PaddleList<T>
{
    /// <summary>The entities of the page.</summary>
    public IReadOnlyList<T>? Data { get; init; }

    /// <summary>The paging data.</summary>
    public PaddleMeta? Meta { get; init; }

    /// <summary><see langword="true"/> when another page exists (<c>meta.pagination.has_more</c>).</summary>
    public bool HasMore => Meta?.Pagination?.HasMore == true;
}

/// <summary>The <c>meta</c> object of a response.</summary>
public sealed record PaddleMeta
{
    /// <summary>The request ID, for support.</summary>
    public string? RequestId { get; init; }

    /// <summary>The paging data of a list.</summary>
    public PaddlePagination? Pagination { get; init; }
}

/// <summary>The <c>meta.pagination</c> object.</summary>
public sealed record PaddlePagination
{
    /// <summary>Whether another page exists. Do not use <c>next</c> for this: Paddle sends it on the last page too.</summary>
    public bool? HasMore { get; init; }

    /// <summary>The page size.</summary>
    public int? PerPage { get; init; }
}

/// <summary>A Paddle subscription.</summary>
public sealed record PaddleSubscription
{
    /// <summary>The ID (<c>sub_…</c>).</summary>
    public string? Id { get; init; }

    /// <summary><c>active</c>, <c>trialing</c>, <c>past_due</c>, <c>paused</c> or <c>canceled</c>.</summary>
    public string? Status { get; init; }

    /// <summary>The currency code.</summary>
    public string? CurrencyCode { get; init; }

    /// <summary>When the subscription started (the start of a trial, when there is one).</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>When the customer was first billed.</summary>
    public DateTimeOffset? FirstBilledAt { get; init; }

    /// <summary>When the next bill is due, or <see langword="null"/>.</summary>
    public DateTimeOffset? NextBilledAt { get; init; }

    /// <summary>When the subscription was paused.</summary>
    public DateTimeOffset? PausedAt { get; init; }

    /// <summary>When the cancel operation was used.</summary>
    public DateTimeOffset? CanceledAt { get; init; }

    /// <summary>The pending change, or <see langword="null"/>.</summary>
    public PaddleScheduledChange? ScheduledChange { get; init; }

    /// <summary>The current period, or <see langword="null"/> for a paused or canceled subscription.</summary>
    public PaddleBillingPeriod? CurrentBillingPeriod { get; init; }

    /// <summary>The <c>custom_data</c> of the host (any JSON value for each key).</summary>
    public IReadOnlyDictionary<string, JsonElement>? CustomData { get; init; }

    /// <summary>The recurring items.</summary>
    public IReadOnlyList<PaddleSubscriptionItem>? Items { get; init; }
}

/// <summary>A pending change of a subscription.</summary>
public sealed record PaddleScheduledChange
{
    /// <summary><c>cancel</c>, <c>pause</c> or <c>resume</c>.</summary>
    public string? Action { get; init; }

    /// <summary>When the change takes effect.</summary>
    public DateTimeOffset? EffectiveAt { get; init; }
}

/// <summary>A billing period.</summary>
public sealed record PaddleBillingPeriod
{
    /// <summary>The start.</summary>
    public DateTimeOffset? StartsAt { get; init; }

    /// <summary>The end.</summary>
    public DateTimeOffset? EndsAt { get; init; }
}

/// <summary>An item of a subscription.</summary>
public sealed record PaddleSubscriptionItem
{
    /// <summary><c>active</c>, <c>inactive</c> or <c>trialing</c>.</summary>
    public string? Status { get; init; }

    /// <summary>The quantity.</summary>
    public long? Quantity { get; init; }

    /// <summary>The trial dates, or <see langword="null"/>.</summary>
    public PaddleBillingPeriod? TrialDates { get; init; }

    /// <summary>The price.</summary>
    public PaddlePrice? Price { get; init; }
}

/// <summary>A price.</summary>
public sealed record PaddlePrice
{
    /// <summary>The ID (<c>pri_…</c>).</summary>
    public string? Id { get; init; }

    /// <summary>The product ID (<c>pro_…</c>).</summary>
    public string? ProductId { get; init; }

    /// <summary>The unit price.</summary>
    public PaddleMoney? UnitPrice { get; init; }
}

/// <summary>An amount in the lowest unit of a currency.</summary>
public sealed record PaddleMoney
{
    /// <summary>The amount as a string of digits.</summary>
    public string? Amount { get; init; }

    /// <summary>The currency code.</summary>
    public string? CurrencyCode { get; init; }
}

/// <summary>A Paddle transaction.</summary>
public sealed record PaddleTransaction
{
    /// <summary>The ID (<c>txn_…</c>).</summary>
    public string? Id { get; init; }

    /// <summary><c>draft</c>, <c>ready</c>, <c>billed</c>, <c>paid</c>, <c>completed</c>, <c>canceled</c> or <c>past_due</c>.</summary>
    public string? Status { get; init; }

    /// <summary>How the transaction was created, for example <c>web</c> or <c>subscription_recurring</c>.</summary>
    public string? Origin { get; init; }

    /// <summary>The subscription ID, or <see langword="null"/> for a one-time transaction.</summary>
    public string? SubscriptionId { get; init; }

    /// <summary>When the transaction was created.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>When the transaction was billed.</summary>
    public DateTimeOffset? BilledAt { get; init; }

    /// <summary>The <c>custom_data</c> of the host.</summary>
    public IReadOnlyDictionary<string, JsonElement>? CustomData { get; init; }

    /// <summary>The items.</summary>
    public IReadOnlyList<PaddleTransactionItem>? Items { get; init; }
}

/// <summary>An item of a transaction.</summary>
public sealed record PaddleTransactionItem
{
    /// <summary>The price.</summary>
    public PaddlePrice? Price { get; init; }

    /// <summary>The quantity.</summary>
    public long? Quantity { get; init; }
}

/// <summary>A Paddle adjustment (a refund, a credit or a chargeback).</summary>
public sealed record PaddleAdjustment
{
    /// <summary>The ID (<c>adj_…</c>).</summary>
    public string? Id { get; init; }

    /// <summary>The action, for example <c>refund</c> or <c>chargeback</c>.</summary>
    public string? Action { get; init; }

    /// <summary><c>full</c> or <c>partial</c>.</summary>
    public string? Type { get; init; }

    /// <summary><c>pending_approval</c>, <c>approved</c>, <c>rejected</c> or <c>reversed</c>.</summary>
    public string? Status { get; init; }

    /// <summary>The transaction ID.</summary>
    public string? TransactionId { get; init; }

    /// <summary>The subscription ID, or <see langword="null"/>.</summary>
    public string? SubscriptionId { get; init; }
}

/// <summary>Filters of <see cref="PaddleVerifier.ListSubscriptionsAsync"/>.</summary>
public sealed record PaddleSubscriptionQuery
{
    /// <summary>A subscription status filter (<c>active</c>, <c>canceled</c>, <c>past_due</c>, <c>paused</c> or <c>trialing</c>), or <see langword="null"/> for all.</summary>
    public string? Status { get; init; }

    /// <summary>A customer ID (<c>ctm_…</c>) filter, or <see langword="null"/>.</summary>
    public string? CustomerId { get; init; }
}
