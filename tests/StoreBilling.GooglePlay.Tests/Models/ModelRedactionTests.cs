using System.Text.Json;
using StoreBilling.GooglePlay.Serialization;

namespace StoreBilling.GooglePlay.Tests.Models;

public class ModelRedactionTests
{
    private static readonly string[] secrets =
    [
        RawModelSamples.PurchaseToken,
        RawModelSamples.LinkedToken,
        "test-token-0002",
        "test-refund-token-0001",
        RawModelSamples.AccountId,
        RawModelSamples.ProfileId,
        "synthetic text",
    ];

    [Fact]
    public void Subscription_hides_tokens_and_account_identifiers()
    {
        var s = JsonSerializer.Deserialize(RawModelSamples.Subscription, GooglePlayJsonContext.Default.SubscriptionPurchaseV2)!;

        var text = s.ToString();

        AssertHidden(text);
        Assert.Contains("SUBSCRIPTION_STATE_ACTIVE", text, StringComparison.Ordinal);
        Assert.Contains("LinkedPurchaseToken = ***", text, StringComparison.Ordinal);
        AssertHidden(s.ExternalAccountIdentifiers!.ToString());
        AssertHidden(s.CanceledStateContext!.ToString());
        Assert.Contains("CANCEL_SURVEY_REASON_OTHERS", s.CanceledStateContext.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void External_account_identifiers_show_which_values_are_set()
    {
        var text = new ExternalAccountIdentifiers { ObfuscatedExternalAccountId = RawModelSamples.AccountId }.ToString();

        Assert.Contains("ObfuscatedExternalAccountId = ***", text, StringComparison.Ordinal);
        Assert.Contains("ObfuscatedExternalProfileId = ,", text, StringComparison.Ordinal);
        AssertHidden(text);
    }

    [Fact]
    public void Product_purchase_hides_account_identifiers()
    {
        var p = JsonSerializer.Deserialize(RawModelSamples.ProductPurchase, GooglePlayJsonContext.Default.ProductPurchaseV2)!;

        var text = p.ToString();

        AssertHidden(text);
        Assert.Contains("GPA.0000-0000-0000-00002", text, StringComparison.Ordinal);
        Assert.Contains("PURCHASED", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(RawModelSamples.SubscriptionNotification)]
    [InlineData(RawModelSamples.OneTimeProductNotification)]
    [InlineData(RawModelSamples.VoidedPurchaseNotification)]
    [InlineData(RawModelSamples.PendingRefundReviewNotification)]
    [InlineData(RawModelSamples.TestNotification)]
    public void Notifications_hide_tokens_and_account_identifiers(string json)
    {
        var n = JsonSerializer.Deserialize(json, GooglePlayJsonContext.Default.DeveloperNotification)!;

        var text = n.ToString();

        AssertHidden(text);
        Assert.Contains("com.example.app", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Notification_blocks_keep_non_secret_values()
    {
        Assert.Contains("NotificationType = 4", new SubscriptionNotification { NotificationType = 4, PurchaseToken = RawModelSamples.PurchaseToken }.ToString(), StringComparison.Ordinal);
        Assert.Contains("Sku = lifetime_unlock", new OneTimeProductNotification { Sku = "lifetime_unlock", PurchaseToken = RawModelSamples.PurchaseToken }.ToString(), StringComparison.Ordinal);
        Assert.Contains("RefundType = 1", new VoidedPurchaseNotification { RefundType = 1, PurchaseToken = RawModelSamples.PurchaseToken }.ToString(), StringComparison.Ordinal);
        Assert.Contains("RefundReason = 7", new PendingRefundReviewNotification { RefundReason = 7, PendingRefundToken = "test-refund-token-0001" }.ToString(), StringComparison.Ordinal);
    }

    private static void AssertHidden(string text)
    {
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }
    }
}
