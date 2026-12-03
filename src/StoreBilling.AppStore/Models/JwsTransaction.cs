using System.Text;
using System.Text.Json;

namespace StoreBilling.AppStore;

/// <summary>
/// The decoded payload of a signed App Store transaction (<c>JWSTransactionDecodedPayload</c>).
/// Store enumerations stay raw strings and numbers, so a new Apple value does not fail. Dates are
/// milliseconds since the Unix epoch. <see cref="object.ToString"/> does not show
/// <see cref="AppAccountToken"/>.
/// </summary>
public sealed record JwsTransaction
{
    /// <summary>The reason for a purchase that is not a normal purchase, if any.</summary>
    public string? AdditionalTransactionReason { get; init; }

    /// <summary>The UUID the app set on the purchase to identify the user.</summary>
    public string? AppAccountToken { get; init; }

    /// <summary>The ID of the app download transaction.</summary>
    public string? AppTransactionId { get; init; }

    /// <summary>The bundle ID of the app.</summary>
    public string? BundleId { get; init; }

    /// <summary>The billing plan type.</summary>
    public string? BillingPlanType { get; init; }

    /// <summary>The ISO 4217 currency code of <see cref="Price"/>.</summary>
    public string? Currency { get; init; }

    /// <summary>The commitment information, as raw JSON.</summary>
    public JsonElement? CommitmentInfo { get; init; }

    /// <summary>The server environment: <c>Production</c> or <c>Sandbox</c>.</summary>
    public string? Environment { get; init; }

    /// <summary>The expiration date of the subscription period.</summary>
    public long? ExpiresDate { get; init; }

    /// <summary>The ownership type: <c>PURCHASED</c>, <c>FAMILY_SHARED</c> or <c>ASSIGNED</c>.</summary>
    public string? InAppOwnershipType { get; init; }

    /// <summary><see langword="true"/> when the user upgraded to another subscription.</summary>
    public bool? IsUpgraded { get; init; }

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

    /// <summary>The purchase date of the original transaction.</summary>
    public long? OriginalPurchaseDate { get; init; }

    /// <summary>The ID of the original transaction.</summary>
    public string? OriginalTransactionId { get; init; }

    /// <summary>The original transaction ID of the previous subscription, if any.</summary>
    public string? PreviousOriginalTransactionId { get; init; }

    /// <summary>The price in milliunits of <see cref="Currency"/>.</summary>
    public long? Price { get; init; }

    /// <summary>The product identifier.</summary>
    public string? ProductId { get; init; }

    /// <summary>The purchase date.</summary>
    public long? PurchaseDate { get; init; }

    /// <summary>The number of items purchased.</summary>
    public int? Quantity { get; init; }

    /// <summary>The date Apple refunded or revoked the transaction, if any.</summary>
    public long? RevocationDate { get; init; }

    /// <summary>The refunded part of the transaction, in thousandths of a percent.</summary>
    public int? RevocationPercentage { get; init; }

    /// <summary>The revocation reason: 0 other, 1 app issue.</summary>
    public int? RevocationReason { get; init; }

    /// <summary>The revocation type: <c>REFUND_FULL</c>, <c>REFUND_PRORATED</c> or <c>FAMILY_REVOKE</c>.</summary>
    public string? RevocationType { get; init; }

    /// <summary>The date Apple signed the data.</summary>
    public long? SignedDate { get; init; }

    /// <summary>The three-letter code of the App Store storefront.</summary>
    public string? Storefront { get; init; }

    /// <summary>The Apple ID of the App Store storefront.</summary>
    public string? StorefrontId { get; init; }

    /// <summary>The subscription group identifier.</summary>
    public string? SubscriptionGroupIdentifier { get; init; }

    /// <summary>The transaction ID.</summary>
    public string? TransactionId { get; init; }

    /// <summary>The cause of the transaction: <c>PURCHASE</c> or <c>RENEWAL</c>.</summary>
    public string? TransactionReason { get; init; }

    /// <summary>
    /// The product type: <c>Auto-Renewable Subscription</c>, <c>Non-Consumable</c>,
    /// <c>Consumable</c> or <c>Non-Renewing Subscription</c>.
    /// </summary>
    public string? Type { get; init; }

    /// <summary>The ID of the subscription purchase event across devices.</summary>
    public string? WebOrderLineItemId { get; init; }

    /// <summary>The Advanced Commerce information, as raw JSON.</summary>
    public JsonElement? AdvancedCommerceInfo { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("TransactionId = ").Append(TransactionId)
            .Append(", OriginalTransactionId = ").Append(OriginalTransactionId)
            .Append(", BundleId = ").Append(BundleId)
            .Append(", ProductId = ").Append(ProductId)
            .Append(", Type = ").Append(Type)
            .Append(", Environment = ").Append(Environment)
            .Append(", PurchaseDate = ").Append(PurchaseDate)
            .Append(", ExpiresDate = ").Append(ExpiresDate)
            .Append(", RevocationDate = ").Append(RevocationDate)
            .Append(", SignedDate = ").Append(SignedDate)
            .Append(", AppAccountToken = ***");
        return true;
    }
}
