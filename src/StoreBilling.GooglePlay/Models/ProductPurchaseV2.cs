using System.Text;
using System.Text.Json;

namespace StoreBilling.GooglePlay;

/// <summary>
/// A one-time product purchase as the Google Play Developer API returns it
/// (<c>purchases.productsv2.getproductpurchasev2</c>). Store enums stay strings. Times are RFC 3339
/// strings. <see cref="object.ToString"/> does not show account identifiers.
/// </summary>
public sealed record ProductPurchaseV2
{
    /// <summary>The resource kind, <c>androidpublisher#productPurchaseV2</c>.</summary>
    public string? Kind { get; init; }

    /// <summary>The items in the purchase.</summary>
    public IReadOnlyList<ProductLineItem>? ProductLineItem { get; init; }

    /// <summary>The state of the purchase.</summary>
    public PurchaseStateContext? PurchaseStateContext { get; init; }

    /// <summary>The acknowledgement state, for example <c>ACKNOWLEDGEMENT_STATE_ACKNOWLEDGED</c>.</summary>
    public string? AcknowledgementState { get; init; }

    /// <summary>The order ID. It can be absent.</summary>
    public string? OrderId { get; init; }

    /// <summary>The time the payment completed (RFC 3339). Absent until the payment completes.</summary>
    public string? PurchaseCompletionTime { get; init; }

    /// <summary>Set when the purchase is a test purchase, as raw JSON.</summary>
    public JsonElement? TestPurchaseContext { get; init; }

    /// <summary>The obfuscated account ID that the app set.</summary>
    public string? ObfuscatedExternalAccountId { get; init; }

    /// <summary>The obfuscated profile ID that the app set.</summary>
    public string? ObfuscatedExternalProfileId { get; init; }

    /// <summary>The ISO 3166-1 alpha-2 billing country or region of the user.</summary>
    public string? RegionCode { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("OrderId = ").Append(OrderId)
            .Append(", PurchaseState = ").Append(PurchaseStateContext?.PurchaseState)
            .Append(", AcknowledgementState = ").Append(AcknowledgementState)
            .Append(", PurchaseCompletionTime = ").Append(PurchaseCompletionTime)
            .Append(", RegionCode = ").Append(RegionCode)
            .Append(", ProductLineItem = ").Append(ProductLineItem?.Count ?? 0)
            .Append(", TestPurchaseContext = ").Append(TestPurchaseContext.HasValue)
            .Append(", ObfuscatedExternalAccountId = ***, ObfuscatedExternalProfileId = ***");
        return true;
    }
}

/// <summary>One item of a one-time purchase.</summary>
public sealed record ProductLineItem
{
    /// <summary>The product ID.</summary>
    public string? ProductId { get; init; }

    /// <summary>The offer details of the item.</summary>
    public ProductOfferDetails? ProductOfferDetails { get; init; }
}

/// <summary>The offer details of a one-time purchase item.</summary>
public sealed record ProductOfferDetails
{
    /// <summary>The purchase option ID.</summary>
    public string? PurchaseOptionId { get; init; }

    /// <summary>The offer ID, if an offer applies.</summary>
    public string? OfferId { get; init; }

    /// <summary>The tags of the offer and the purchase option.</summary>
    public IReadOnlyList<string>? OfferTags { get; init; }

    /// <summary>The offer token that the app used for the purchase.</summary>
    public string? OfferToken { get; init; }

    /// <summary>The quantity of the item.</summary>
    public int? Quantity { get; init; }

    /// <summary>The quantity that is not refunded yet. It reflects partial and full refunds.</summary>
    public int? RefundableQuantity { get; init; }

    /// <summary>The consumption state, for example <c>CONSUMPTION_STATE_CONSUMED</c>.</summary>
    public string? ConsumptionState { get; init; }

    /// <summary>Information about a pre-order, as raw JSON.</summary>
    public JsonElement? PreorderOfferDetails { get; init; }

    /// <summary>Information about a rental, as raw JSON.</summary>
    public JsonElement? RentOfferDetails { get; init; }
}

/// <summary>The state of a one-time purchase.</summary>
public sealed record PurchaseStateContext
{
    /// <summary>The state: <c>PURCHASED</c>, <c>CANCELLED</c>, <c>PENDING</c> or <c>PURCHASE_STATE_UNSPECIFIED</c>.</summary>
    public string? PurchaseState { get; init; }
}
