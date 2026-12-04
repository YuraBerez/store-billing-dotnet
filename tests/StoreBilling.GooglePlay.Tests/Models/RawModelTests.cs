using System.Text.Json;
using StoreBilling.GooglePlay.Serialization;

namespace StoreBilling.GooglePlay.Tests.Models;

public class RawModelTests
{
    private const long EventTime = 1772360430123;

    [Fact]
    public void Subscription_is_read()
    {
        var s = JsonSerializer.Deserialize(RawModelSamples.Subscription, GooglePlayJsonContext.Default.SubscriptionPurchaseV2)!;

        Assert.Equal("androidpublisher#subscriptionPurchaseV2", s.Kind);
        Assert.Equal("US", s.RegionCode);
        Assert.Equal("2026-03-01T10:20:30.123Z", s.StartTime);
        Assert.Equal("SUBSCRIPTION_STATE_ACTIVE", s.SubscriptionState);
        Assert.Equal("GPA.0000-0000-0000-00001", s.LatestOrderId);
        Assert.Equal(RawModelSamples.LinkedToken, s.LinkedPurchaseToken);
        Assert.Equal("ACKNOWLEDGEMENT_STATE_ACKNOWLEDGED", s.AcknowledgementState);
        Assert.Equal(JsonValueKind.Object, s.TestPurchase?.ValueKind);
        Assert.Equal(RawModelSamples.AccountId, s.ExternalAccountIdentifiers?.ObfuscatedExternalAccountId);
        Assert.Equal(RawModelSamples.ProfileId, s.ExternalAccountIdentifiers?.ObfuscatedExternalProfileId);
        Assert.Equal("2026-03-05T00:00:00Z", s.CanceledStateContext?.UserInitiatedCancellation?.CancelTime);
        Assert.Equal("CANCEL_SURVEY_REASON_OTHERS", s.CanceledStateContext?.UserInitiatedCancellation?.CancelSurveyResult?.Reason);
        Assert.Null(s.CanceledStateContext?.DeveloperInitiatedCancellation);
        Assert.Equal("2026-04-01T00:00:00Z", s.PausedStateContext?.AutoResumeTime);
        Assert.NotNull(s.InGracePeriodStateContext);
        Assert.Null(s.OnHoldStateContext);
        Assert.NotNull(s.OutOfAppPurchaseContext);
        Assert.Equal("etag-0001", s.Etag);

        Assert.Equal(2, s.LineItems!.Count);
        var item = s.LineItems[0];
        Assert.Equal("premium_monthly", item.ProductId);
        Assert.Equal("2026-04-01T10:20:30.123456789Z", item.ExpiryTime);
        Assert.Equal("GPA.0000-0000-0000-00001..0", item.LatestSuccessfulOrderId);
        Assert.True(item.AutoRenewingPlan?.AutoRenewEnabled);
        Assert.Equal(new Money { CurrencyCode = "USD", Units = 4, Nanos = 990_000_000 }, item.AutoRenewingPlan?.RecurringPrice);
        Assert.Equal("premium_yearly", item.AutoRenewingPlan?.PlanTransitionDetails?.ProductId);
        Assert.Equal("yearly", item.AutoRenewingPlan?.PlanTransitionDetails?.BasePlanId);
        Assert.Equal("SCHEDULED", item.AutoRenewingPlan?.PlanTransitionDetails?.TransitionInfo?.TransitionState);
        Assert.Equal(49, item.AutoRenewingPlan?.PlanTransitionDetails?.TransitionInfo?.Price?.Units);
        Assert.NotNull(item.AutoRenewingPlan?.PriceChangeDetails);
        Assert.Equal("monthly", item.OfferDetails?.BasePlanId);
        Assert.Equal("intro", item.OfferDetails?.OfferId);
        Assert.Equal(["tag-a", "tag-b"], item.OfferDetails?.OfferTags);
        Assert.NotNull(item.OfferPhase?.FreeTrial);
        Assert.Null(item.OfferPhase?.BasePrice);
        Assert.NotNull(item.SignupPromotion?.VanityCode);
        Assert.Null(item.SignupPromotion?.OneTimeCode);
        Assert.Equal("premium_yearly", item.DeferredItemReplacement?.ProductId);
        Assert.NotNull(item.DeferredItemRemoval);
        Assert.Equal(JsonValueKind.Array, item.DeveloperTargetedOffers?.ValueKind);

        var prepaid = s.LineItems[1];
        Assert.Null(prepaid.AutoRenewingPlan);
        Assert.Equal("2026-03-10T00:00:00Z", prepaid.PrepaidPlan?.AllowExtendAfterTime);
        Assert.NotNull(prepaid.OfferPhase?.BasePrice);
    }

    [Fact]
    public void Product_purchase_is_read()
    {
        var p = JsonSerializer.Deserialize(RawModelSamples.ProductPurchase, GooglePlayJsonContext.Default.ProductPurchaseV2)!;

        Assert.Equal("androidpublisher#productPurchaseV2", p.Kind);
        Assert.Equal("PURCHASED", p.PurchaseStateContext?.PurchaseState);
        Assert.Equal("ACKNOWLEDGEMENT_STATE_PENDING", p.AcknowledgementState);
        Assert.Equal("GPA.0000-0000-0000-00002", p.OrderId);
        Assert.Equal("2026-03-01T10:20:30Z", p.PurchaseCompletionTime);
        Assert.Equal("TEST", p.TestPurchaseContext?.GetProperty("fopType").GetString());
        Assert.Equal(RawModelSamples.AccountId, p.ObfuscatedExternalAccountId);
        Assert.Equal(RawModelSamples.ProfileId, p.ObfuscatedExternalProfileId);
        Assert.Equal("DE", p.RegionCode);
        var item = Assert.Single(p.ProductLineItem!);
        Assert.Equal("lifetime_unlock", item.ProductId);
        var offer = item.ProductOfferDetails!;
        Assert.Equal("buy", offer.PurchaseOptionId);
        Assert.Equal("launch", offer.OfferId);
        Assert.Equal(["tag-a"], offer.OfferTags);
        Assert.Equal("offer-token-0001", offer.OfferToken);
        Assert.Equal(2, offer.Quantity);
        Assert.Equal(1, offer.RefundableQuantity);
        Assert.Equal("CONSUMPTION_STATE_YET_TO_BE_CONSUMED", offer.ConsumptionState);
        Assert.NotNull(offer.RentOfferDetails);
        Assert.Null(offer.PreorderOfferDetails);
    }

    [Fact]
    public void Subscription_notification_is_read_with_event_time_as_string()
    {
        var n = Notification(RawModelSamples.SubscriptionNotification);

        Assert.Equal("1.0", n.Version);
        Assert.Equal("com.example.app", n.PackageName);
        Assert.Equal(EventTime, n.EventTimeMillis);
        Assert.Equal("1.0", n.SubscriptionNotification?.Version);
        Assert.Equal(4, n.SubscriptionNotification?.NotificationType);
        Assert.Equal(RawModelSamples.PurchaseToken, n.SubscriptionNotification?.PurchaseToken);
        Assert.Null(n.OneTimeProductNotification);
        Assert.Null(n.VoidedPurchaseNotification);
        Assert.Null(n.PendingRefundReviewNotification);
        Assert.Null(n.TestNotification);
    }

    [Fact]
    public void One_time_notification_is_read_with_event_time_as_number()
    {
        var n = Notification(RawModelSamples.OneTimeProductNotification);

        Assert.Equal(EventTime, n.EventTimeMillis);
        Assert.Equal("1.0", n.OneTimeProductNotification?.Version);
        Assert.Equal(1, n.OneTimeProductNotification?.NotificationType);
        Assert.Equal(RawModelSamples.PurchaseToken, n.OneTimeProductNotification?.PurchaseToken);
        Assert.Equal("lifetime_unlock", n.OneTimeProductNotification?.Sku);
    }

    [Fact]
    public void Voided_purchase_notification_is_read()
    {
        var n = Notification(RawModelSamples.VoidedPurchaseNotification);

        Assert.Equal(RawModelSamples.PurchaseToken, n.VoidedPurchaseNotification?.PurchaseToken);
        Assert.Equal("GPA.0000-0000-0000-00003", n.VoidedPurchaseNotification?.OrderId);
        Assert.Equal(1, n.VoidedPurchaseNotification?.ProductType);
        Assert.Equal(2, n.VoidedPurchaseNotification?.RefundType);
    }

    [Fact]
    public void Pending_refund_review_notification_is_read()
    {
        var n = Notification(RawModelSamples.PendingRefundReviewNotification);
        var review = n.PendingRefundReviewNotification!;

        Assert.Equal("1.0", review.Version);
        Assert.Equal("test-refund-token-0001", review.PendingRefundToken);
        Assert.Equal("GPA.0000-0000-0000-00004", review.OrderId);
        Assert.Equal(7, review.RefundReason);
        Assert.Equal(RawModelSamples.AccountId, review.ObfuscatedAccountId);
        Assert.Equal(RawModelSamples.ProfileId, review.ObfuscatedProfileId);
    }

    [Fact]
    public void Test_notification_is_read()
    {
        var n = Notification(RawModelSamples.TestNotification);

        Assert.Equal("1.0", n.TestNotification?.Version);
        Assert.Null(n.SubscriptionNotification);
    }

    [Fact]
    public void Unknown_fields_blocks_and_values_do_not_fail()
    {
        var n = Notification("""
            {
              "version": "2.0",
              "packageName": "com.example.app",
              "eventTimeMillis": "1772360430123",
              "futureNotification": { "notificationType": 1 },
              "subscriptionNotification": { "notificationType": "99", "purchaseToken": "test-token-0001", "newField": [1, 2] }
            }
            """);

        Assert.Equal(99, n.SubscriptionNotification?.NotificationType);

        var s = JsonSerializer.Deserialize("""{ "subscriptionState": "SUBSCRIPTION_STATE_FUTURE", "acknowledgementState": "NEW_STATE" }""", GooglePlayJsonContext.Default.SubscriptionPurchaseV2)!;
        Assert.Equal("SUBSCRIPTION_STATE_FUTURE", s.SubscriptionState);
        Assert.Null(s.LineItems);
    }

    [Fact]
    public void Money_units_are_read_from_string_and_number()
    {
        var fromString = JsonSerializer.Deserialize("""{ "lineItems": [ { "autoRenewingPlan": { "recurringPrice": { "units": "-12", "nanos": -500000000 } } } ] }""", GooglePlayJsonContext.Default.SubscriptionPurchaseV2)!;
        var fromNumber = JsonSerializer.Deserialize("""{ "lineItems": [ { "autoRenewingPlan": { "recurringPrice": { "units": 9223372036854775807 } } } ] }""", GooglePlayJsonContext.Default.SubscriptionPurchaseV2)!;

        Assert.Equal(-12, fromString.LineItems![0].AutoRenewingPlan!.RecurringPrice!.Units);
        Assert.Equal(-500_000_000, fromString.LineItems[0].AutoRenewingPlan!.RecurringPrice!.Nanos);
        Assert.Equal(long.MaxValue, fromNumber.LineItems![0].AutoRenewingPlan!.RecurringPrice!.Units);
    }

    [Fact]
    public void Event_time_that_is_not_a_number_fails()
    {
        Assert.Throws<JsonException>(() => Notification("""{ "eventTimeMillis": "yesterday" }"""));
    }

    private static DeveloperNotification Notification(string json) =>
        JsonSerializer.Deserialize(json, GooglePlayJsonContext.Default.DeveloperNotification)!;
}
