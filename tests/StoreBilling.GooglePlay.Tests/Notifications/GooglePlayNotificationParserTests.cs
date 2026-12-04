using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using StoreBilling.GooglePlay.Tests.Fakes;
using StoreBilling.GooglePlay.Tests.Models;
using StoreBilling.GooglePlay.Tests.TestOidc;

namespace StoreBilling.GooglePlay.Tests.Notifications;

public sealed class GooglePlayNotificationParserTests : IDisposable
{
    private const string MessageId = "1000000000000001";
    private static readonly DateTimeOffset PublishTime = new(2026, 3, 1, 10, 20, 31, 456, TimeSpan.Zero);

    private readonly TestOidcKey key = new();
    private readonly PushVerifierHarness harness;
    private readonly FakeTimeProvider clock = new(ApiHarness.Now);
    private FakeHttpMessageHandler api = FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}");

    public GooglePlayNotificationParserTests()
    {
        harness = new PushVerifierHarness();
        harness.Handler.Serve(harness.CertificatesUrl, key.Jwks());
    }

    public void Dispose()
    {
        harness.Dispose();
        key.Dispose();
    }

    private string ValidHeader => "Bearer " + key.Sign(PushClaims.Valid());

    private ListLogger<GooglePlayNotificationParser> Logger { get; } = new();

    private GooglePlayNotificationParser Parser(Action<GooglePlayOptions>? configure = null)
    {
        configure?.Invoke(harness.Options);
        return new GooglePlayNotificationParser(
            harness.Verifier,
            ApiHarness.Client(api, harness.Options, timeProvider: clock),
            Microsoft.Extensions.Options.Options.Create(harness.Options),
            Logger);
    }

    private static byte[] Push(string data, string? messageId = MessageId, string? publishTime = "2026-03-01T10:20:31.456Z", bool snakeCase = false)
    {
        var message = new JsonObject { ["data"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(data)) };
        if (messageId is not null)
        {
            message[snakeCase ? "message_id" : "messageId"] = messageId;
        }

        if (publishTime is not null)
        {
            message[snakeCase ? "publish_time" : "publishTime"] = publishTime;
        }

        return Encoding.UTF8.GetBytes(new JsonObject { ["message"] = message, ["subscription"] = "projects/example/subscriptions/play" }.ToJsonString());
    }

    private static string Notification(string block, string packageName = "com.example.app", string eventTime = "\"1772360430123\"") =>
        $$"""{"version":"1.0","packageName":"{{packageName}}","eventTimeMillis":{{eventTime}},{{block}}}""";

    private static string SubscriptionBlock(int type) => $$"""
        "subscriptionNotification":{"version":"1.0","notificationType":{{type}},"purchaseToken":"test-token-0001"}
        """;

    private static string VoidedBlock(int productType, int refundType) => $$"""
        "voidedPurchaseNotification":{"purchaseToken":"test-token-0001","orderId":"GPA.0000-0000-0000-00003","productType":{{productType}},"refundType":{{refundType}}}
        """;

    private const string OneTimeBlock = """
        "oneTimeProductNotification":{"version":"1.0","notificationType":1,"purchaseToken":"test-token-0001","sku":"lifetime_unlock"}
        """;

    private static string SubscriptionJson(string state, string cancel = "") => $$"""
        {"subscriptionState":"{{state}}",{{cancel}}"lineItems":[{"productId":"premium_monthly","expiryTime":"2026-04-01T00:00:00Z"}]}
        """;

    /// <summary>Answers every API call with <paramref name="json"/> and moves the clock forward by one second.</summary>
    private FakeHttpMessageHandler AdvanceOnEveryCall(string json) => FakeHttpMessageHandler.Route(_ =>
    {
        clock.Advance(TimeSpan.FromSeconds(1));
        return FakeHttpMessageHandler.Response(HttpStatusCode.OK, json);
    });

    private static Task<GooglePlayNotification> Pull(GooglePlayNotificationParser parser, string data) =>
        parser.ParseMessageAsync(MessageId, Encoding.UTF8.GetBytes(data), PublishTime);

    [Fact]
    public async Task Push_subscription_notification_resolves_the_state()
    {
        api = FakeHttpMessageHandler.Json(HttpStatusCode.OK, SubscriptionJson("SUBSCRIPTION_STATE_ACTIVE"));

        var notification = await Parser().ParsePushAsync(Push(RawModelSamples.SubscriptionNotification), ValidHeader);

        Assert.Equal(Store.GooglePlay, notification.Store);
        Assert.Equal(MessageId, notification.NotificationId);
        Assert.Equal(NotificationKind.SubscriptionPurchased, notification.Kind);
        Assert.Equal("subscriptionNotification", notification.RawType);
        Assert.Equal("4", notification.RawSubtype);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1772360430123), notification.SentAt);
        Assert.Equal(PublishTime, notification.PublishTime);
        Assert.Equal("com.example.app", notification.PackageName);
        Assert.Equal(ApiHarness.Token, notification.PurchaseToken);
        Assert.Equal("premium_monthly", notification.ProductId);
        Assert.Equal(StoreEnvironment.Production, notification.Environment);
        Assert.Equal(SubscriptionStatus.Active, notification.Subscription!.Status);
        Assert.Null(notification.Purchase);
        Assert.EndsWith("subscriptionsv2/tokens/test-token-0001", Assert.Single(api.Requests).Uri.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal(4001, Assert.Single(Logger.Entries).EventId.Id);
    }

    [Fact]
    public async Task Push_accepts_snake_case_fields()
    {
        var notification = await Parser(o => o.ResolveState = false).ParsePushAsync(Push(RawModelSamples.TestNotification, snakeCase: true), ValidHeader);

        Assert.Equal(MessageId, notification.NotificationId);
        Assert.Equal(PublishTime, notification.PublishTime);
        Assert.Equal(NotificationKind.Test, notification.Kind);
    }

    [Fact]
    public async Task Token_is_checked_before_the_body()
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Parser().ParsePushAsync("not json"u8.ToArray(), "Bearer not-a-jwt"));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
        Assert.Contains("JWT", e.Message, StringComparison.Ordinal);
        Assert.Empty(api.Requests);
    }

    [Fact]
    public async Task Missing_token_is_rejected()
    {
        await Assert.ThrowsAsync<SignatureVerificationException>(() => Parser().ParsePushAsync(Push(RawModelSamples.TestNotification), null));
    }

    [Fact]
    public async Task Body_larger_than_64_KiB_is_rejected()
    {
        var body = new byte[(64 * 1024) + 1];

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Parser().ParsePushAsync(body, ValidHeader));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    public static TheoryData<string> BadBodies => new()
    {
        "not json",
        "null",
        "{}",
        """{"message":{"messageId":"1","publishTime":"2026-03-01T10:20:31Z"}}""",
        """{"message":{"data":"e30=","publishTime":"2026-03-01T10:20:31Z"}}""",
        """{"message":{"data":"e30=","messageId":"1"}}""",
        """{"message":{"data":"e30=","messageId":"1","publishTime":"yesterday"}}""",
        """{"message":{"data":"%%%","messageId":"1","publishTime":"2026-03-01T10:20:31Z"}}""",
    };

    [Theory]
    [MemberData(nameof(BadBodies))]
    public async Task Bad_envelope_is_malformed(string body)
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Parser().ParsePushAsync(Encoding.UTF8.GetBytes(body), ValidHeader));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Fact]
    public async Task Pull_message_needs_no_token()
    {
        var notification = await Pull(Parser(o => o.ResolveState = false), RawModelSamples.SubscriptionNotification);

        Assert.Equal(NotificationKind.SubscriptionPurchased, notification.Kind);
        Assert.Null(notification.Subscription);
        Assert.Null(notification.Environment);
        Assert.Null(notification.ProductId);
        Assert.Empty(api.Requests);
        Assert.Empty(harness.Handler.Requests);
    }

    [Fact]
    public async Task One_time_notification_resolves_the_purchase()
    {
        api = AdvanceOnEveryCall(RawModelSamples.ProductPurchase);

        var notification = await Pull(Parser(), Notification(OneTimeBlock));

        Assert.Equal(NotificationKind.PurchaseCompleted, notification.Kind);
        Assert.Equal("oneTimeProductNotification", notification.RawType);
        Assert.Equal("lifetime_unlock", notification.ProductId);
        Assert.Equal(StoreEnvironment.Sandbox, notification.Environment);
        Assert.Equal(PurchaseState.Purchased, notification.Purchase!.State);
        Assert.Equal(ApiHarness.Now, notification.Purchase.ObservedAt);
        Assert.EndsWith("productsv2/tokens/test-token-0001", Assert.Single(api.Requests).Uri.AbsoluteUri, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", RevocationReason.Unknown)]
    [InlineData("\"canceledStateContext\":{\"developerInitiatedCancellation\":{}},", RevocationReason.Other)]
    [InlineData("\"canceledStateContext\":{\"systemInitiatedCancellation\":{}},", RevocationReason.Other)]
    [InlineData("\"canceledStateContext\":{\"userInitiatedCancellation\":{}},", RevocationReason.Unknown)]
    public async Task Revoke_notification_sets_revoked_with_a_reason(string cancel, RevocationReason reason)
    {
        api = FakeHttpMessageHandler.Json(HttpStatusCode.OK, SubscriptionJson("SUBSCRIPTION_STATE_EXPIRED", cancel));

        var notification = await Pull(Parser(), Notification(SubscriptionBlock(12)));

        Assert.Equal(NotificationKind.SubscriptionRevoked, notification.Kind);
        Assert.Equal(SubscriptionStatus.Revoked, notification.Subscription!.Status);
        Assert.Equal(reason, notification.Subscription.RevocationReason);
    }

    [Fact]
    public async Task Resolved_snapshots_are_observed_before_the_fetch()
    {
        api = AdvanceOnEveryCall(SubscriptionJson("SUBSCRIPTION_STATE_EXPIRED"));

        var revoked = await Pull(Parser(), Notification(SubscriptionBlock(12)));
        var refunded = await Pull(Parser(), Notification(VoidedBlock(1, 1)));

        Assert.Equal(ApiHarness.Now, revoked.Subscription!.ObservedAt);
        Assert.Equal(ApiHarness.Now.AddSeconds(1), refunded.Subscription!.ObservedAt);
    }

    [Fact]
    public async Task Revoke_notification_keeps_a_state_that_is_not_expired()
    {
        api = FakeHttpMessageHandler.Json(HttpStatusCode.OK, SubscriptionJson("SUBSCRIPTION_STATE_ACTIVE"));

        var notification = await Pull(Parser(), Notification(SubscriptionBlock(12)));

        Assert.Equal(SubscriptionStatus.Active, notification.Subscription!.Status);
        Assert.Equal(RevocationReason.None, notification.Subscription.RevocationReason);
    }

    [Theory]
    [InlineData("", RevocationReason.Unknown)]
    [InlineData("\"canceledStateContext\":{\"developerInitiatedCancellation\":{}},", RevocationReason.Other)]
    public async Task Voided_full_refund_of_a_subscription_sets_refunded(string cancel, RevocationReason reason)
    {
        api = FakeHttpMessageHandler.Json(HttpStatusCode.OK, SubscriptionJson("SUBSCRIPTION_STATE_EXPIRED", cancel));

        var notification = await Pull(Parser(), Notification(VoidedBlock(1, 1)));

        Assert.Equal(NotificationKind.Refunded, notification.Kind);
        Assert.Equal("voidedPurchaseNotification", notification.RawType);
        Assert.Equal("1", notification.RawSubtype);
        Assert.Equal(SubscriptionStatus.Refunded, notification.Subscription!.Status);
        Assert.Equal(reason, notification.Subscription.RevocationReason);
    }

    [Theory]
    [InlineData("SUBSCRIPTION_STATE_ACTIVE", SubscriptionStatus.Active)]
    [InlineData("SUBSCRIPTION_STATE_CANCELED", SubscriptionStatus.Active)]
    [InlineData("SUBSCRIPTION_STATE_IN_GRACE_PERIOD", SubscriptionStatus.GracePeriod)]
    public async Task Voided_full_refund_of_one_order_keeps_a_live_subscription(string state, SubscriptionStatus expected)
    {
        api = FakeHttpMessageHandler.Json(HttpStatusCode.OK, SubscriptionJson(state));

        var notification = await Pull(Parser(), Notification(VoidedBlock(1, 1)));

        Assert.Equal(NotificationKind.Refunded, notification.Kind);
        Assert.Equal(expected, notification.Subscription!.Status);
        Assert.Equal(RevocationReason.None, notification.Subscription.RevocationReason);
    }

    [Fact]
    public async Task Voided_partial_refund_of_a_subscription_keeps_the_state()
    {
        api = FakeHttpMessageHandler.Json(HttpStatusCode.OK, SubscriptionJson("SUBSCRIPTION_STATE_ACTIVE"));

        var notification = await Pull(Parser(), Notification(VoidedBlock(1, 2)));

        Assert.Equal(SubscriptionStatus.Active, notification.Subscription!.Status);
    }

    [Fact]
    public async Task Voided_one_time_purchase_resolves_the_purchase()
    {
        api = FakeHttpMessageHandler.Json(HttpStatusCode.OK, """{"purchaseStateContext":{"purchaseState":"PURCHASED"},"productLineItem":[{"productId":"lifetime_unlock","productOfferDetails":{"quantity":1,"refundableQuantity":0}}]}""");

        var notification = await Pull(Parser(), Notification(VoidedBlock(2, 1)));

        Assert.Equal(PurchaseState.Refunded, notification.Purchase!.State);
        Assert.Equal("lifetime_unlock", notification.ProductId);
    }

    [Fact]
    public async Task Voided_with_an_unknown_product_type_has_no_snapshot()
    {
        var notification = await Pull(Parser(), Notification(VoidedBlock(3, 1)));

        Assert.Null(notification.Subscription);
        Assert.Null(notification.Purchase);
        Assert.Empty(api.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Gone)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Voided_with_a_token_too_old_returns_the_notification_without_a_snapshot(HttpStatusCode status)
    {
        api = FakeHttpMessageHandler.Route(_ => FakeHttpMessageHandler.Error(status));

        var notification = await Pull(Parser(), Notification(VoidedBlock(1, 1)));

        Assert.Equal(NotificationKind.Refunded, notification.Kind);
        Assert.Null(notification.Subscription);
        Assert.Equal("GPA.0000-0000-0000-00003", notification.Payload.VoidedPurchaseNotification!.OrderId);
        Assert.Contains(Logger.Entries, e => e.EventId.Id == 4002);
    }

    [Fact]
    public async Task Transient_error_propagates_for_a_voided_notification()
    {
        api = FakeHttpMessageHandler.Route(_ => FakeHttpMessageHandler.Error(HttpStatusCode.ServiceUnavailable));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Pull(Parser(), Notification(VoidedBlock(2, 1))));

        Assert.True(e.IsTransient);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task Api_error_propagates_for_a_subscription_notification(HttpStatusCode status)
    {
        api = FakeHttpMessageHandler.Route(_ => FakeHttpMessageHandler.Error(status));

        await Assert.ThrowsAsync<StoreApiException>(() => Pull(Parser(), Notification(SubscriptionBlock(4))));
    }

    [Fact]
    public async Task Test_purchase_is_rejected_when_sandbox_is_not_accepted()
    {
        api = FakeHttpMessageHandler.Json(HttpStatusCode.OK, RawModelSamples.ProductPurchase);

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Pull(Parser(o => o.AcceptedEnvironments = StoreEnvironments.Production), Notification(OneTimeBlock)));

        Assert.Equal(VerificationFailure.EnvironmentNotAccepted, e.Failure);
    }

    [Theory]
    [InlineData(nameof(RawModelSamples.TestNotification), NotificationKind.Test, "testNotification")]
    [InlineData(nameof(RawModelSamples.PendingRefundReviewNotification), NotificationKind.RefundReviewRequested, "pendingRefundReviewNotification")]
    public async Task Notifications_without_a_purchase_token_make_no_call(string sample, NotificationKind kind, string rawType)
    {
        var data = (string)typeof(RawModelSamples).GetField(sample)!.GetValue(null)!;

        var notification = await Pull(Parser(), data);

        Assert.Equal(kind, notification.Kind);
        Assert.Equal(rawType, notification.RawType);
        Assert.Null(notification.RawSubtype);
        Assert.Null(notification.PurchaseToken);
        Assert.Empty(api.Requests);
    }

    [Fact]
    public async Task Notification_without_a_known_block_is_unknown()
    {
        var notification = await Pull(Parser(), """{"version":"1.0","packageName":"com.example.app","eventTimeMillis":"1772360430123","futureNotification":{}}""");

        Assert.Equal(NotificationKind.Unknown, notification.Kind);
        Assert.Equal("unknown", notification.RawType);
    }

    [Fact]
    public async Task Two_blocks_are_malformed()
    {
        var data = Notification(SubscriptionBlock(4) + "," + """ "testNotification":{"version":"1.0"} """);

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Pull(Parser(), data));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Theory]
    [InlineData("com.example.other")]
    [InlineData("COM.EXAMPLE.APP")]
    public async Task Other_package_is_rejected(string packageName)
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Pull(Parser(), Notification(SubscriptionBlock(4), packageName)));

        Assert.Equal(VerificationFailure.AppIdentityMismatch, e.Failure);
        Assert.Empty(api.Requests);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("""{"packageName":"com.example.app","eventTimeMillis":"x","testNotification":{}}""")]
    [InlineData("""{"packageName":"com.example.app","testNotification":{}}""")]
    [InlineData("""{"packageName":"com.example.app","eventTimeMillis":-1,"testNotification":{}}""")]
    [InlineData("""{"packageName":"com.example.app","eventTimeMillis":"253402300800000","testNotification":{}}""")]
    public async Task Bad_message_data_is_malformed(string data)
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Pull(Parser(), data));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Fact]
    public async Task Message_data_larger_than_64_KiB_is_rejected()
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Parser().ParseMessageAsync(MessageId, new byte[(64 * 1024) + 1], PublishTime));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Fact]
    public async Task Message_id_is_required()
    {
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Parser().ParseMessageAsync("", "{}"u8.ToArray(), PublishTime));
    }

    [Fact]
    public async Task To_string_hides_the_purchase_token()
    {
        api = FakeHttpMessageHandler.Json(HttpStatusCode.OK, SubscriptionJson("SUBSCRIPTION_STATE_ACTIVE"));

        var text = (await Pull(Parser(), RawModelSamples.SubscriptionNotification)).ToString();

        Assert.DoesNotContain(ApiHarness.Token, text, StringComparison.Ordinal);
        Assert.Contains("PurchaseToken = ***", text, StringComparison.Ordinal);
        Assert.Contains("NotificationId = " + MessageId, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_checks_arguments()
    {
        var options = Microsoft.Extensions.Options.Options.Create(harness.Options);
        var client = ApiHarness.Client(api);

        Assert.Throws<ArgumentNullException>(() => new GooglePlayNotificationParser(null!, client, options, Logger));
        Assert.Throws<ArgumentNullException>(() => new GooglePlayNotificationParser(harness.Verifier, null!, options, Logger));
        Assert.Throws<ArgumentNullException>(() => new GooglePlayNotificationParser(harness.Verifier, client, null!, Logger));
        Assert.Throws<ArgumentNullException>(() => new GooglePlayNotificationParser(harness.Verifier, client, options, null!));
    }
}
