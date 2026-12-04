using System.Text;

namespace StoreBilling.GooglePlay;

/// <summary>
/// One page of voided purchases (<c>purchases.voidedpurchases.list</c>). Pass
/// <see cref="TokenPagination.NextPageToken"/> in <see cref="VoidedPurchasesRequest.PageToken"/> to get
/// the next page.
/// </summary>
public sealed record VoidedPurchasesListResponse
{
    /// <summary>The voided purchases of this page. <see langword="null"/> or empty when there are none.</summary>
    public IReadOnlyList<VoidedPurchase>? VoidedPurchases { get; init; }

    /// <summary>The page tokens. <see cref="TokenPagination.NextPageToken"/> is not set on the last page.</summary>
    public TokenPagination? TokenPagination { get; init; }

    /// <summary>General page information.</summary>
    public PageInfo? PageInfo { get; init; }
}

/// <summary>The page tokens of a list response.</summary>
public sealed record TokenPagination
{
    /// <summary>The token of the next page, if any.</summary>
    public string? NextPageToken { get; init; }

    /// <summary>The token of the previous page, if any.</summary>
    public string? PreviousPageToken { get; init; }
}

/// <summary>General page information of a list response.</summary>
public sealed record PageInfo
{
    /// <summary>The total number of results.</summary>
    public int? TotalResults { get; init; }

    /// <summary>The number of results in the page.</summary>
    public int? ResultPerPage { get; init; }

    /// <summary>The index of the first result of the page.</summary>
    public int? StartIndex { get; init; }
}

/// <summary>
/// A voided purchase: a one-time purchase or a subscription order that was canceled, refunded or
/// charged back. Google does not say if it is a subscription or a one-time purchase; resolve the
/// token with the API when you need to know. Codes stay numbers, so a new Google value never fails
/// deserialization. <see cref="object.ToString"/> does not show the purchase token.
/// </summary>
public sealed record VoidedPurchase
{
    /// <summary>The resource kind, <c>androidpublisher#voidedPurchase</c>.</summary>
    public string? Kind { get; init; }

    /// <summary>The purchase token. Subscription renewals share one token; use <see cref="OrderId"/> to tell them apart.</summary>
    public string? PurchaseToken { get; init; }

    /// <summary>The order ID. It identifies a one-time purchase, a subscription purchase or a renewal.</summary>
    public string? OrderId { get; init; }

    /// <summary>The time of the purchase, in milliseconds since the Unix epoch.</summary>
    public long? PurchaseTimeMillis { get; init; }

    /// <summary>The time the purchase was voided, in milliseconds since the Unix epoch.</summary>
    public long? VoidedTimeMillis { get; init; }

    /// <summary>Who voided the purchase: 0 user, 1 developer, 2 Google.</summary>
    public int? VoidedSource { get; init; }

    /// <summary>
    /// Why the purchase was voided: 0 other, 1 remorse, 2 not received, 3 defective, 4 accidental
    /// purchase, 5 fraud, 6 friendly fraud, 7 chargeback, 8 unacknowledged purchase.
    /// </summary>
    public int? VoidedReason { get; init; }

    /// <summary>The refunded quantity of a quantity-based partial refund, if any.</summary>
    public int? VoidedQuantity { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("OrderId = ").Append(OrderId)
            .Append(", VoidedTimeMillis = ").Append(VoidedTimeMillis)
            .Append(", VoidedSource = ").Append(VoidedSource)
            .Append(", VoidedReason = ").Append(VoidedReason)
            .Append(", VoidedQuantity = ").Append(VoidedQuantity)
            .Append(", PurchaseToken = ***");
        return true;
    }
}

/// <summary>The filters and the page of a <see cref="PlayDeveloperApiClient.ListVoidedPurchasesAsync"/> call.</summary>
public sealed record VoidedPurchasesRequest
{
    /// <summary>
    /// The oldest time the purchase was seen as voided. Google accepts at most 30 days back and uses
    /// that as the default. Ignored when <see cref="PageToken"/> is set.
    /// </summary>
    public DateTimeOffset? StartTime { get; init; }

    /// <summary>The newest time the purchase was seen as voided. Default: now. Ignored when <see cref="PageToken"/> is set.</summary>
    public DateTimeOffset? EndTime { get; init; }

    /// <summary>
    /// <see langword="true"/> to include voided subscription orders; <see langword="false"/> (default)
    /// returns one-time purchases only. Subscription renewals share one purchase token, so
    /// deduplicate on <see cref="VoidedPurchase.OrderId"/>.
    /// </summary>
    public bool IncludeSubscriptions { get; init; }

    /// <summary><see langword="true"/> to include quantity-based partial refunds (<see cref="VoidedPurchase.VoidedQuantity"/>).</summary>
    public bool IncludeQuantityBasedPartialRefund { get; init; }

    /// <summary>The largest number of results in one page, or <see langword="null"/> for the Google default.</summary>
    public int? MaxResults { get; init; }

    /// <summary>The <see cref="TokenPagination.NextPageToken"/> of the previous page, if any.</summary>
    public string? PageToken { get; init; }
}
