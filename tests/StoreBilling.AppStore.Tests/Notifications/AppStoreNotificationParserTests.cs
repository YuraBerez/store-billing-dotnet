using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StoreBilling.AppStore.Tests.TestPki;

namespace StoreBilling.AppStore.Tests.Notifications;

public sealed class AppStoreNotificationParserTests : IDisposable
{
    private readonly TestCertificateAuthority ca = TestCertificateAuthority.Create();

    public void Dispose() => ca.Dispose();

    [Fact]
    public async Task Subscription_notification_has_verified_data_and_a_snapshot()
    {
        var payload = Notification("DID_RENEW", "BILLING_RECOVERY", TestPayloads.Transaction(), TestPayloads.RenewalInfo());

        var notification = await Parser().ParseAsync(Sign(payload));

        Assert.Equal(Store.AppStore, notification.Store);
        Assert.Equal(NotificationKind.SubscriptionRecovered, notification.Kind);
        Assert.Equal("DID_RENEW", notification.RawType);
        Assert.Equal("BILLING_RECOVERY", notification.RawSubtype);
        Assert.Equal(TestPayloads.NotificationUuid, notification.NotificationId);
        Assert.Equal(TestPayloads.SignedDate, notification.SentAt);
        Assert.Equal(StoreEnvironment.Sandbox, notification.Environment);
        Assert.NotNull(notification.Transaction);
        Assert.NotNull(notification.RenewalInfo);
        Assert.Null(notification.Purchase);
        var subscription = Assert.IsType<SubscriptionSnapshot>(notification.Subscription);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.True(subscription.AutoRenews);
    }

    [Fact]
    public async Task One_time_charge_has_a_purchase_snapshot()
    {
        var transaction = TestPayloads.Transaction();
        transaction["type"] = "Non-Consumable";
        var payload = Notification("ONE_TIME_CHARGE", null, transaction, renewal: null);

        var notification = await Parser().ParseAsync(Sign(payload));

        Assert.Equal(NotificationKind.PurchaseCompleted, notification.Kind);
        Assert.Null(notification.Subscription);
        Assert.Null(notification.RenewalInfo);
        Assert.Equal(PurchaseState.Purchased, Assert.IsType<PurchaseSnapshot>(notification.Purchase).State);
    }

    [Fact]
    public async Task Snapshots_are_observed_at_the_signed_date_of_the_notification()
    {
        var signedDate = TestPayloads.SignedDate.AddMinutes(5);
        var subscriptionPayload = Notification("DID_RENEW", null, TestPayloads.Transaction(), TestPayloads.RenewalInfo());
        subscriptionPayload["signedDate"] = signedDate.ToUnixTimeMilliseconds();
        var oneTime = TestPayloads.Transaction();
        oneTime["type"] = "Non-Consumable";
        var purchasePayload = Notification("ONE_TIME_CHARGE", null, oneTime, renewal: null);
        purchasePayload["signedDate"] = signedDate.ToUnixTimeMilliseconds();

        var subscription = await Parser().ParseAsync(Sign(subscriptionPayload));
        var purchase = await Parser().ParseAsync(Sign(purchasePayload));

        Assert.Equal(signedDate, subscription.Subscription!.ObservedAt);
        Assert.Equal(signedDate, purchase.Purchase!.ObservedAt);
    }

    [Fact]
    public async Task Data_without_signed_values_has_no_snapshot()
    {
        var payload = Notification("TEST", null, transaction: null, renewal: null);

        var notification = await Parser().ParseAsync(Sign(payload));

        Assert.Equal(NotificationKind.Test, notification.Kind);
        Assert.Null(notification.Transaction);
        Assert.Null(notification.Subscription);
        Assert.Null(notification.Purchase);
    }

    [Theory]
    [InlineData("summary", "RENEWAL_EXTENSION", NotificationKind.SubscriptionRenewalExtended)]
    [InlineData("appData", "METADATA_UPDATE", NotificationKind.MetadataUpdate)]
    [InlineData("externalPurchaseToken", "EXTERNAL_PURCHASE_TOKEN", NotificationKind.ExternalPurchaseToken)]
    [InlineData("unclaimInfo", "UNCLAIM_SEATS", NotificationKind.SeatsChanged)]
    public async Task Notification_without_data_returns_the_kind_and_no_snapshot(string block, string type, NotificationKind kind)
    {
        var payload = TestPayloads.Notification(block, environment: "Production", notificationType: type);

        var notification = await Parser().ParseAsync(Sign(payload));

        Assert.Equal(kind, notification.Kind);
        Assert.Equal(StoreEnvironment.Production, notification.Environment);
        Assert.Null(notification.Transaction);
        Assert.Null(notification.Subscription);
        Assert.Null(notification.Purchase);
    }

    [Theory]
    [InlineData("summary")]
    [InlineData("appData")]
    [InlineData("externalPurchaseToken")]
    [InlineData("unclaimInfo")]
    public async Task Notification_without_data_and_with_a_wrong_bundle_id_is_rejected(string block)
    {
        var payload = TestPayloads.Notification(block, bundleId: "com.example.other");

        await AssertMismatch(Sign(payload));
    }

    [Theory]
    [InlineData("summary")]
    [InlineData("appData")]
    [InlineData("externalPurchaseToken")]
    [InlineData("unclaimInfo")]
    public async Task Production_notification_without_app_apple_id_is_rejected(string block)
    {
        var payload = TestPayloads.Notification(block, environment: "Production", appAppleId: null);

        await AssertMismatch(Sign(payload));
    }

    [Fact]
    public async Task Notification_without_any_block_is_rejected()
    {
        var payload = TestPayloads.Notification();
        payload.Remove("data");

        await AssertMismatch(Sign(payload));
    }

    [Fact]
    public async Task Nested_transaction_from_another_environment_is_rejected()
    {
        var payload = Notification("DID_RENEW", null, TestPayloads.Transaction("Production"), TestPayloads.RenewalInfo());

        await AssertMismatch(Sign(payload));
    }

    [Fact]
    public async Task Nested_transaction_of_another_app_is_rejected()
    {
        var payload = Notification("DID_RENEW", null, TestPayloads.Transaction(bundleId: "com.example.other"), renewal: null);

        await AssertMismatch(Sign(payload));
    }

    [Fact]
    public async Task Nested_renewal_info_of_another_subscription_is_rejected()
    {
        var renewal = TestPayloads.RenewalInfo();
        renewal["originalTransactionId"] = "1000000000000077";
        var payload = Notification("DID_RENEW", null, TestPayloads.Transaction(), renewal);

        await AssertMismatch(Sign(payload));
    }

    [Fact]
    public async Task Nested_renewal_info_from_another_environment_is_rejected()
    {
        var payload = Notification("DID_RENEW", null, TestPayloads.Transaction(), TestPayloads.RenewalInfo("Production"));

        await AssertMismatch(Sign(payload));
    }

    [Fact]
    public async Task Nested_value_that_is_not_signed_by_the_chain_is_rejected()
    {
        var payload = Notification("DID_RENEW", null, transaction: null, renewal: null);
        payload["data"]!["signedTransactionInfo"] = "synthetic.signed.transaction";

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Parser().ParseAsync(Sign(payload)));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Fact]
    public async Task Null_payload_is_an_argument_error()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => Parser().ParseAsync(null!));
    }

    private async Task AssertMismatch(string signedPayload)
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Parser().ParseAsync(signedPayload));
        Assert.Equal(VerificationFailure.AppIdentityMismatch, e.Failure);
    }

    private AppStoreNotificationParser Parser() =>
        new(VerifierFactory.Create(ca), NullLogger<AppStoreNotificationParser>.Instance);

    private string Sign(JsonObject payload) => TestJws.Sign(payload.ToJsonString(), ca);

    private JsonObject Notification(string type, string? subtype, JsonObject? transaction, JsonObject? renewal)
    {
        var payload = TestPayloads.Notification(notificationType: type);
        payload["subtype"] = subtype;
        var data = payload["data"]!.AsObject();
        data.Remove("signedTransactionInfo");
        data.Remove("signedRenewalInfo");
        if (transaction is not null)
        {
            data["signedTransactionInfo"] = Sign(transaction);
        }

        if (renewal is not null)
        {
            data["signedRenewalInfo"] = Sign(renewal);
        }

        return payload;
    }
}
