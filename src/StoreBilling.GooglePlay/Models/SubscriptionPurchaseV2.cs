using System.Text;
using System.Text.Json;

namespace StoreBilling.GooglePlay;

/// <summary>
/// A subscription purchase as the Google Play Developer API returns it
/// (<c>purchases.subscriptionsv2.get</c>). Store enums stay strings, so a new Google value never
/// fails deserialization. Times are RFC 3339 strings. <c>subscribeWithGoogleInfo</c> is not modeled
/// (personal data). <see cref="object.ToString"/> does not show tokens or account identifiers.
/// </summary>
public sealed record SubscriptionPurchaseV2
{
    /// <summary>The resource kind, <c>androidpublisher#subscriptionPurchaseV2</c>.</summary>
    public string? Kind { get; init; }

    /// <summary>The ISO 3166-1 alpha-2 billing country or region of the user.</summary>
    public string? RegionCode { get; init; }

    /// <summary>The items in the subscription. A bundle has more than one item.</summary>
    public IReadOnlyList<SubscriptionPurchaseLineItem>? LineItems { get; init; }

    /// <summary>The time the subscription was granted (RFC 3339). Not set for a pending subscription.</summary>
    public string? StartTime { get; init; }

    /// <summary>The subscription state, for example <c>SUBSCRIPTION_STATE_ACTIVE</c>.</summary>
    public string? SubscriptionState { get; init; }

    /// <summary>The order ID of the latest order. Older responses only; use the line item <c>latestSuccessfulOrderId</c>.</summary>
    public string? LatestOrderId { get; init; }

    /// <summary>The purchase token of the old subscription after an upgrade, downgrade or resubscription.</summary>
    public string? LinkedPurchaseToken { get; init; }

    /// <summary>Information that is set only when the state is <c>SUBSCRIPTION_STATE_PAUSED</c>.</summary>
    public PausedStateContext? PausedStateContext { get; init; }

    /// <summary>Information that is set only when the state is <c>SUBSCRIPTION_STATE_CANCELED</c> or <c>SUBSCRIPTION_STATE_EXPIRED</c>.</summary>
    public CanceledStateContext? CanceledStateContext { get; init; }

    /// <summary>Information about the grace period, as raw JSON.</summary>
    public JsonElement? InGracePeriodStateContext { get; init; }

    /// <summary>Information about the account hold, as raw JSON.</summary>
    public JsonElement? OnHoldStateContext { get; init; }

    /// <summary>Present (an empty object) when the purchase is a test purchase.</summary>
    public JsonElement? TestPurchase { get; init; }

    /// <summary>The acknowledgement state, for example <c>ACKNOWLEDGEMENT_STATE_ACKNOWLEDGED</c>.</summary>
    public string? AcknowledgementState { get; init; }

    /// <summary>The account identifiers that the app set on the purchase.</summary>
    public ExternalAccountIdentifiers? ExternalAccountIdentifiers { get; init; }

    /// <summary>Information about a purchase made outside the app, as raw JSON. It can contain a purchase token.</summary>
    public JsonElement? OutOfAppPurchaseContext { get; init; }

    /// <summary>The entity tag of the resource.</summary>
    public string? Etag { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("SubscriptionState = ").Append(SubscriptionState)
            .Append(", AcknowledgementState = ").Append(AcknowledgementState)
            .Append(", StartTime = ").Append(StartTime)
            .Append(", RegionCode = ").Append(RegionCode)
            .Append(", LineItems = ").Append(LineItems?.Count ?? 0)
            .Append(", TestPurchase = ").Append(TestPurchase.HasValue)
            .Append(", LinkedPurchaseToken = ***, ExternalAccountIdentifiers = ***");
        return true;
    }
}

/// <summary>One item of a subscription purchase.</summary>
public sealed record SubscriptionPurchaseLineItem
{
    /// <summary>The product ID of the subscription.</summary>
    public string? ProductId { get; init; }

    /// <summary>The end of the current period of the item (RFC 3339).</summary>
    public string? ExpiryTime { get; init; }

    /// <summary>The order ID of the latest successful order of the item.</summary>
    public string? LatestSuccessfulOrderId { get; init; }

    /// <summary>Set when the item renews automatically.</summary>
    public AutoRenewingPlan? AutoRenewingPlan { get; init; }

    /// <summary>Set when the item is prepaid (no automatic renewal).</summary>
    public PrepaidPlan? PrepaidPlan { get; init; }

    /// <summary>The base plan and the offer of the item.</summary>
    public OfferDetails? OfferDetails { get; init; }

    /// <summary>The current pricing phase of the item.</summary>
    public OfferPhase? OfferPhase { get; init; }

    /// <summary>The promotion the user applied at sign-up, if any.</summary>
    public SignupPromotion? SignupPromotion { get; init; }

    /// <summary>The item that replaces this item at the next renewal, if any.</summary>
    public DeferredItemReplacement? DeferredItemReplacement { get; init; }

    /// <summary>Set when the item is removed at the next renewal, as raw JSON.</summary>
    public JsonElement? DeferredItemRemoval { get; init; }

    /// <summary>The item that this item replaced, as raw JSON.</summary>
    public JsonElement? ItemReplacement { get; init; }

    /// <summary>The developer-targeted offers of the item, as raw JSON.</summary>
    public JsonElement? DeveloperTargetedOffers { get; init; }
}

/// <summary>Information about an item that renews automatically.</summary>
public sealed record AutoRenewingPlan
{
    /// <summary><see langword="true"/> when the item renews at the end of the period.</summary>
    public bool? AutoRenewEnabled { get; init; }

    /// <summary>The price of the next renewal, without discounts and taxes.</summary>
    public Money? RecurringPrice { get; init; }

    /// <summary>Information about a price change, as raw JSON.</summary>
    public JsonElement? PriceChangeDetails { get; init; }

    /// <summary>Information about a plan transition, if any.</summary>
    public PlanTransitionDetails? PlanTransitionDetails { get; init; }

    /// <summary>Information about an installment plan, as raw JSON.</summary>
    public JsonElement? InstallmentDetails { get; init; }

    /// <summary>Information about a price step-up consent, as raw JSON.</summary>
    public JsonElement? PriceStepUpConsentDetails { get; init; }
}

/// <summary>Information about a prepaid item.</summary>
public sealed record PrepaidPlan
{
    /// <summary>The time after which the user can extend the plan (RFC 3339).</summary>
    public string? AllowExtendAfterTime { get; init; }
}

/// <summary>The base plan and the offer of an item.</summary>
public sealed record OfferDetails
{
    /// <summary>The base plan ID.</summary>
    public string? BasePlanId { get; init; }

    /// <summary>The offer ID, if an offer applies.</summary>
    public string? OfferId { get; init; }

    /// <summary>The tags of the offer and the base plan.</summary>
    public IReadOnlyList<string>? OfferTags { get; init; }
}

/// <summary>The current pricing phase of an item. Exactly one property is set; each is raw JSON.</summary>
public sealed record OfferPhase
{
    /// <summary>Set when the item is in the base price phase.</summary>
    public JsonElement? BasePrice { get; init; }

    /// <summary>Set when the item is in a free trial.</summary>
    public JsonElement? FreeTrial { get; init; }

    /// <summary>Set when the item is in an introductory price phase.</summary>
    public JsonElement? IntroductoryPrice { get; init; }

    /// <summary>Set when the item is in a proration period.</summary>
    public JsonElement? ProrationPeriod { get; init; }
}

/// <summary>The promotion a user applied at sign-up. One property is set.</summary>
public sealed record SignupPromotion
{
    /// <summary>Set (an empty object) when the user applied a one-time code.</summary>
    public JsonElement? OneTimeCode { get; init; }

    /// <summary>Set when the user applied a vanity code; it contains the promotion code.</summary>
    public JsonElement? VanityCode { get; init; }
}

/// <summary>An amount of money (<c>google.type.Money</c>).</summary>
public sealed record Money
{
    /// <summary>The ISO 4217 currency code.</summary>
    public string? CurrencyCode { get; init; }

    /// <summary>The whole units of the amount.</summary>
    public long? Units { get; init; }

    /// <summary>The nano (10^-9) units of the amount. It has the same sign as <see cref="Units"/>.</summary>
    public int? Nanos { get; init; }
}

/// <summary>Information about a scheduled or completed plan transition.</summary>
public sealed record PlanTransitionDetails
{
    /// <summary>The product ID after the transition.</summary>
    public string? ProductId { get; init; }

    /// <summary>The base plan ID after the transition.</summary>
    public string? BasePlanId { get; init; }

    /// <summary>The offer ID after the transition.</summary>
    public string? OfferId { get; init; }

    /// <summary>The state of the transition.</summary>
    public TransitionInfo? TransitionInfo { get; init; }
}

/// <summary>The state of a plan transition.</summary>
public sealed record TransitionInfo
{
    /// <summary>The state, for example <c>SCHEDULED</c> or <c>COMPLETED</c>.</summary>
    public string? TransitionState { get; init; }

    /// <summary>The expected time of the transition (RFC 3339).</summary>
    public string? ExpectedTransitionTime { get; init; }

    /// <summary>The base plan price after the transition.</summary>
    public Money? Price { get; init; }
}

/// <summary>The item that replaces an item at the next renewal.</summary>
public sealed record DeferredItemReplacement
{
    /// <summary>The product ID of the new item.</summary>
    public string? ProductId { get; init; }
}

/// <summary>Information about a canceled subscription. One cancellation property is set.</summary>
public sealed record CanceledStateContext
{
    /// <summary>Set when the user canceled the subscription.</summary>
    public UserInitiatedCancellation? UserInitiatedCancellation { get; init; }

    /// <summary>Set when Google canceled the subscription, as raw JSON.</summary>
    public JsonElement? SystemInitiatedCancellation { get; init; }

    /// <summary>Set when the developer canceled or revoked the subscription, as raw JSON.</summary>
    public JsonElement? DeveloperInitiatedCancellation { get; init; }

    /// <summary>Set when another subscription replaced this one, as raw JSON.</summary>
    public JsonElement? ReplacementCancellation { get; init; }
}

/// <summary>Information about a cancellation by the user.</summary>
public sealed record UserInitiatedCancellation
{
    /// <summary>The time the user canceled (RFC 3339).</summary>
    public string? CancelTime { get; init; }

    /// <summary>The answer of the user to the cancel survey, if any.</summary>
    public CancelSurveyResult? CancelSurveyResult { get; init; }
}

/// <summary>The answer of a user to the cancel survey.</summary>
public sealed record CancelSurveyResult
{
    /// <summary>The reason, for example <c>CANCEL_SURVEY_REASON_COST_RELATED</c>.</summary>
    public string? Reason { get; init; }

    /// <summary>The text the user wrote. <see cref="object.ToString"/> does not show it.</summary>
    public string? ReasonUserInput { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Reason = ").Append(Reason).Append(", ReasonUserInput = ***");
        return true;
    }
}

/// <summary>Information about a paused subscription.</summary>
public sealed record PausedStateContext
{
    /// <summary>The time the subscription resumes automatically (RFC 3339).</summary>
    public string? AutoResumeTime { get; init; }
}

/// <summary>The account identifiers that the app set on a purchase. <see cref="object.ToString"/> does not show them.</summary>
public sealed record ExternalAccountIdentifiers
{
    /// <summary>The obfuscated account ID that the app set.</summary>
    public string? ObfuscatedExternalAccountId { get; init; }

    /// <summary>The obfuscated profile ID that the app set.</summary>
    public string? ObfuscatedExternalProfileId { get; init; }

    /// <summary>The account ID from an external system, if any.</summary>
    public string? ExternalAccountId { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("ObfuscatedExternalAccountId = ").Append(Mask(ObfuscatedExternalAccountId))
            .Append(", ObfuscatedExternalProfileId = ").Append(Mask(ObfuscatedExternalProfileId))
            .Append(", ExternalAccountId = ").Append(Mask(ExternalAccountId));
        return true;
    }

    private static string Mask(string? value) => value is null ? "" : "***";
}
