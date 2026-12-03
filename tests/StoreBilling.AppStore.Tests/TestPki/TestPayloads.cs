using System.Text.Json.Nodes;

namespace StoreBilling.AppStore.Tests.TestPki;

/// <summary>Synthetic App Store payloads with neutral values.</summary>
internal static class TestPayloads
{
    public const string BundleId = "com.example.app";
    public const long AppAppleId = 1234567890;
    public const string ProductId = "premium_monthly";
    public const string TransactionId = "1000000000000002";
    public const string OriginalTransactionId = "1000000000000001";
    public const string AccountToken = "00000000-0000-4000-8000-000000000001";
    public const string NotificationUuid = "00000000-0000-4000-8000-000000000002";
    public const string RequestIdentifier = "00000000-0000-4000-8000-000000000003";
    public const string ExternalPurchaseId = "external-purchase-1";

    public static readonly DateTimeOffset SignedDate = new(2025, 6, 1, 12, 0, 0, TimeSpan.Zero);

    public static JsonObject Transaction(string? environment = "Sandbox", string? bundleId = BundleId) => new()
    {
        ["transactionId"] = TransactionId,
        ["originalTransactionId"] = OriginalTransactionId,
        ["webOrderLineItemId"] = "1000000000000003",
        ["bundleId"] = bundleId,
        ["productId"] = ProductId,
        ["subscriptionGroupIdentifier"] = "20000001",
        ["purchaseDate"] = SignedDate.AddDays(-1).ToUnixTimeMilliseconds(),
        ["originalPurchaseDate"] = SignedDate.AddDays(-30).ToUnixTimeMilliseconds(),
        ["expiresDate"] = SignedDate.AddDays(29).ToUnixTimeMilliseconds(),
        ["quantity"] = 1,
        ["type"] = "Auto-Renewable Subscription",
        ["appAccountToken"] = AccountToken,
        ["inAppOwnershipType"] = "PURCHASED",
        ["signedDate"] = SignedDate.ToUnixTimeMilliseconds(),
        ["environment"] = environment,
        ["transactionReason"] = "RENEWAL",
        ["storefront"] = "USA",
        ["storefrontId"] = "143441",
        ["price"] = 4990,
        ["currency"] = "USD",
        ["offerType"] = 1,
        ["offerDiscountType"] = "FREE_TRIAL",
        ["isUpgraded"] = false,
        ["appTransactionId"] = "704000000000000001",
    };

    public static JsonObject RenewalInfo(string? environment = "Sandbox") => new()
    {
        ["originalTransactionId"] = OriginalTransactionId,
        ["autoRenewProductId"] = ProductId,
        ["productId"] = ProductId,
        ["autoRenewStatus"] = 1,
        ["isInBillingRetryPeriod"] = false,
        ["signedDate"] = SignedDate.ToUnixTimeMilliseconds(),
        ["environment"] = environment,
        ["recentSubscriptionStartDate"] = SignedDate.AddDays(-30).ToUnixTimeMilliseconds(),
        ["renewalDate"] = SignedDate.AddDays(29).ToUnixTimeMilliseconds(),
        ["renewalPrice"] = 4990,
        ["currency"] = "USD",
        ["eligibleWinBackOfferIds"] = new JsonArray("winback_1"),
    };

    /// <summary>A notification with one block. <paramref name="block"/> is the block property name.</summary>
    public static JsonObject Notification(
        string block = "data",
        string? environment = "Sandbox",
        string? bundleId = BundleId,
        long? appAppleId = AppAppleId,
        string notificationType = "DID_RENEW")
    {
        var content = new JsonObject();
        if (appAppleId is not null)
        {
            content["appAppleId"] = appAppleId;
        }

        if (bundleId is not null)
        {
            content["bundleId"] = bundleId;
        }

        switch (block)
        {
            case "data":
                content["bundleVersion"] = "1.0";
                content["environment"] = environment;
                content["status"] = 1;
                content["signedTransactionInfo"] = "synthetic.signed.transaction";
                content["signedRenewalInfo"] = "synthetic.signed.renewal";
                break;
            case "summary":
                content["environment"] = environment;
                content["requestIdentifier"] = RequestIdentifier;
                content["productId"] = ProductId;
                content["storefrontCountryCodes"] = new JsonArray("USA");
                content["succeededCount"] = 5;
                content["failedCount"] = 0;
                break;
            case "externalPurchaseToken":
                // No environment field: the "SANDBOX" prefix of externalPurchaseId marks Sandbox.
                content["externalPurchaseId"] = environment == "Sandbox"
                    ? "SANDBOX_" + ExternalPurchaseId
                    : ExternalPurchaseId;
                content["tokenCreationDate"] = SignedDate.ToUnixTimeMilliseconds();
                break;
            case "appData":
                content["environment"] = environment;
                content["signedAppTransactionInfo"] = "synthetic.signed.app-transaction";
                break;
            case "unclaimInfo":
                content["environment"] = environment;
                content["originalTransactionId"] = OriginalTransactionId;
                content["unclaimSeatIds"] = new JsonArray("seat-1");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(block));
        }

        return new JsonObject
        {
            ["notificationType"] = notificationType,
            ["subtype"] = "BILLING_RECOVERY",
            ["notificationUUID"] = NotificationUuid,
            ["version"] = "2.0",
            ["signedDate"] = SignedDate.ToUnixTimeMilliseconds(),
            [block] = content,
        };
    }
}
