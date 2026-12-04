namespace StoreBilling.GooglePlay.Tests.Models;

/// <summary>Synthetic JSON in the shape of the Google discovery schema and the RTDN reference.</summary>
internal static class RawModelSamples
{
    public const string PurchaseToken = "test-token-0001";
    public const string LinkedToken = "test-token-0000";
    public const string AccountId = "test-account-0001";
    public const string ProfileId = "test-profile-0001";

    public const string Subscription = """
        {
          "kind": "androidpublisher#subscriptionPurchaseV2",
          "regionCode": "US",
          "startTime": "2026-03-01T10:20:30.123Z",
          "subscriptionState": "SUBSCRIPTION_STATE_ACTIVE",
          "latestOrderId": "GPA.0000-0000-0000-00001",
          "linkedPurchaseToken": "test-token-0000",
          "acknowledgementState": "ACKNOWLEDGEMENT_STATE_ACKNOWLEDGED",
          "testPurchase": {},
          "externalAccountIdentifiers": {
            "obfuscatedExternalAccountId": "test-account-0001",
            "obfuscatedExternalProfileId": "test-profile-0001"
          },
          "canceledStateContext": {
            "userInitiatedCancellation": {
              "cancelTime": "2026-03-05T00:00:00Z",
              "cancelSurveyResult": { "reason": "CANCEL_SURVEY_REASON_OTHERS", "reasonUserInput": "synthetic text" }
            }
          },
          "pausedStateContext": { "autoResumeTime": "2026-04-01T00:00:00Z" },
          "inGracePeriodStateContext": { "renewalDeclined": {} },
          "outOfAppPurchaseContext": { "expiredPurchaseToken": "test-token-0002" },
          "subscribeWithGoogleInfo": { "emailAddress": "user@example.com" },
          "etag": "etag-0001",
          "someFutureField": { "value": 1 },
          "lineItems": [
            {
              "productId": "premium_monthly",
              "expiryTime": "2026-04-01T10:20:30.123456789Z",
              "latestSuccessfulOrderId": "GPA.0000-0000-0000-00001..0",
              "autoRenewingPlan": {
                "autoRenewEnabled": true,
                "recurringPrice": { "currencyCode": "USD", "units": "4", "nanos": 990000000 },
                "planTransitionDetails": {
                  "productId": "premium_yearly",
                  "basePlanId": "yearly",
                  "transitionInfo": { "transitionState": "SCHEDULED", "expectedTransitionTime": "2026-04-01T10:20:30Z", "price": { "currencyCode": "USD", "units": "49" } }
                },
                "priceChangeDetails": { "priceChangeState": "OUTSTANDING" }
              },
              "offerDetails": { "basePlanId": "monthly", "offerId": "intro", "offerTags": ["tag-a", "tag-b"] },
              "offerPhase": { "freeTrial": {} },
              "signupPromotion": { "vanityCode": { "promotionCode": "PROMO1" } },
              "deferredItemReplacement": { "productId": "premium_yearly" },
              "deferredItemRemoval": {},
              "developerTargetedOffers": [ { "offerId": "offer-1" } ]
            },
            {
              "productId": "addon_prepaid",
              "expiryTime": "2026-03-15T00:00:00Z",
              "prepaidPlan": { "allowExtendAfterTime": "2026-03-10T00:00:00Z" },
              "offerPhase": { "basePrice": {} }
            }
          ]
        }
        """;

    public const string ProductPurchase = """
        {
          "kind": "androidpublisher#productPurchaseV2",
          "productLineItem": [
            {
              "productId": "lifetime_unlock",
              "productOfferDetails": {
                "purchaseOptionId": "buy",
                "offerId": "launch",
                "offerTags": ["tag-a"],
                "offerToken": "offer-token-0001",
                "quantity": 2,
                "refundableQuantity": 1,
                "consumptionState": "CONSUMPTION_STATE_YET_TO_BE_CONSUMED",
                "rentOfferDetails": {}
              }
            }
          ],
          "purchaseStateContext": { "purchaseState": "PURCHASED" },
          "acknowledgementState": "ACKNOWLEDGEMENT_STATE_PENDING",
          "orderId": "GPA.0000-0000-0000-00002",
          "purchaseCompletionTime": "2026-03-01T10:20:30Z",
          "testPurchaseContext": { "fopType": "TEST" },
          "obfuscatedExternalAccountId": "test-account-0001",
          "obfuscatedExternalProfileId": "test-profile-0001",
          "regionCode": "DE"
        }
        """;

    public const string SubscriptionNotification = """
        {
          "version": "1.0",
          "packageName": "com.example.app",
          "eventTimeMillis": "1772360430123",
          "subscriptionNotification": {
            "version": "1.0",
            "notificationType": 4,
            "purchaseToken": "test-token-0001"
          }
        }
        """;

    public const string OneTimeProductNotification = """
        {
          "version": "1.0",
          "packageName": "com.example.app",
          "eventTimeMillis": 1772360430123,
          "oneTimeProductNotification": {
            "version": "1.0",
            "notificationType": 1,
            "purchaseToken": "test-token-0001",
            "sku": "lifetime_unlock"
          }
        }
        """;

    public const string VoidedPurchaseNotification = """
        {
          "version": "1.0",
          "packageName": "com.example.app",
          "eventTimeMillis": "1772360430123",
          "voidedPurchaseNotification": {
            "purchaseToken": "test-token-0001",
            "orderId": "GPA.0000-0000-0000-00003",
            "productType": 1,
            "refundType": 2
          }
        }
        """;

    public const string PendingRefundReviewNotification = """
        {
          "version": "1.0",
          "packageName": "com.example.app",
          "eventTimeMillis": "1772360430123",
          "pendingRefundReviewNotification": {
            "version": "1.0",
            "pendingRefundToken": "test-refund-token-0001",
            "orderId": "GPA.0000-0000-0000-00004",
            "refundReason": 7,
            "obfuscatedAccountId": "test-account-0001",
            "obfuscatedProfileId": "test-profile-0001"
          }
        }
        """;

    public const string TestNotification = """
        {
          "version": "1.0",
          "packageName": "com.example.app",
          "eventTimeMillis": "1772360430123",
          "testNotification": { "version": "1.0" }
        }
        """;
}
