using System.Text;
using System.Text.Json;

namespace StoreBilling.AppStore;

/// <summary>
/// The decoded payload of signed App Store renewal info (<c>JWSRenewalInfoDecodedPayload</c>).
/// It has no bundle ID. Dates are milliseconds since the Unix epoch.
/// <see cref="object.ToString"/> does not show <see cref="AppAccountToken"/>.
/// </summary>
public sealed record JwsRenewalInfo
{
    /// <summary>The UUID the app set on the purchase to identify the user.</summary>
    public string? AppAccountToken { get; init; }

    /// <summary>The ID of the app download transaction.</summary>
    public string? AppTransactionId { get; init; }

    /// <summary>The product identifier that renews at the next billing period.</summary>
    public string? AutoRenewProductId { get; init; }

    /// <summary>The renewal status: 1 on, 0 off.</summary>
    public int? AutoRenewStatus { get; init; }

    /// <summary>The ISO 4217 currency code of <see cref="RenewalPrice"/>.</summary>
    public string? Currency { get; init; }

    /// <summary>The commitment information, as raw JSON.</summary>
    public JsonElement? CommitmentInfo { get; init; }

    /// <summary>The win-back offer IDs the user can redeem.</summary>
    public IReadOnlyList<string>? EligibleWinBackOfferIds { get; init; }

    /// <summary>The server environment: <c>Production</c> or <c>Sandbox</c>.</summary>
    public string? Environment { get; init; }

    /// <summary>The reason the subscription expired.</summary>
    public int? ExpirationIntent { get; init; }

    /// <summary>The end of the billing grace period, if any.</summary>
    public long? GracePeriodExpiresDate { get; init; }

    /// <summary><see langword="true"/> when Apple still tries to renew the subscription.</summary>
    public bool? IsInBillingRetryPeriod { get; init; }

    /// <summary>The multi-seat information, as raw JSON.</summary>
    public JsonElement? MultiSeatInfo { get; init; }

    /// <summary>The payment mode of the offer, for example <c>FREE_TRIAL</c>.</summary>
    public string? OfferDiscountType { get; init; }

    /// <summary>The offer identifier, if any.</summary>
    public string? OfferIdentifier { get; init; }

    /// <summary>The duration of the offer (ISO 8601).</summary>
    public string? OfferPeriod { get; init; }

    /// <summary>The offer type: 1 introductory, 2 promotional, 3 offer code, 4 win-back, 5 retention.</summary>
    public int? OfferType { get; init; }

    /// <summary>The ID of the original transaction.</summary>
    public string? OriginalTransactionId { get; init; }

    /// <summary>The status of a price increase.</summary>
    public int? PriceIncreaseStatus { get; init; }

    /// <summary>The product identifier of the current subscription.</summary>
    public string? ProductId { get; init; }

    /// <summary>The start date of the most recent chain of continuous subscription periods.</summary>
    public long? RecentSubscriptionStartDate { get; init; }

    /// <summary>The billing plan type at the next renewal.</summary>
    public string? RenewalBillingPlanType { get; init; }

    /// <summary>The date the subscription renews.</summary>
    public long? RenewalDate { get; init; }

    /// <summary>The renewal price in milliunits of <see cref="Currency"/>.</summary>
    public long? RenewalPrice { get; init; }

    /// <summary>The number of items at the next renewal.</summary>
    public int? RenewalQuantity { get; init; }

    /// <summary>The date Apple signed the data.</summary>
    public long? SignedDate { get; init; }

    /// <summary>The Advanced Commerce information, as raw JSON.</summary>
    public JsonElement? AdvancedCommerceInfo { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("OriginalTransactionId = ").Append(OriginalTransactionId)
            .Append(", ProductId = ").Append(ProductId)
            .Append(", AutoRenewProductId = ").Append(AutoRenewProductId)
            .Append(", AutoRenewStatus = ").Append(AutoRenewStatus)
            .Append(", Environment = ").Append(Environment)
            .Append(", RenewalDate = ").Append(RenewalDate)
            .Append(", SignedDate = ").Append(SignedDate)
            .Append(", AppAccountToken = ***");
        return true;
    }
}
