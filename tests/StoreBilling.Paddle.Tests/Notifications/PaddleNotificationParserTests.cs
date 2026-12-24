using StoreBilling.Paddle.Tests.Fakes;

namespace StoreBilling.Paddle.Tests.Notifications;

public sealed class PaddleNotificationParserTests
{
    private const string Sub = "sub_01hv8x4k2n3p5q6r7s8t9v0w1x";
    private const string Txn = "txn_01hv8x4k2n3p5q6r7s8t9v0w1x";
    private const string Adj = "adj_01hv8x4k2n3p5q6r7s8t9v0w1x";

    private readonly PaddleWebhook hook = new();

    private PaddleNotification Parse(string type, string data)
    {
        var (body, header) = hook.Signed(type, data);
        return hook.Parser().Parse(body, header);
    }

    private static string SubscriptionData(string? scheduledAction = null)
    {
        var scheduled = scheduledAction is null ? "null" : $"{{\"action\":\"{scheduledAction}\",\"effective_at\":\"2027-01-01T00:00:00Z\"}}";
        return $"{{\"id\":\"{Sub}\",\"status\":\"active\",\"scheduled_change\":{scheduled}}}";
    }

    private static string TransactionData(string origin, string? subscriptionId, string status = "completed")
    {
        var sub = subscriptionId is null ? "null" : $"\"{subscriptionId}\"";
        return $"{{\"id\":\"{Txn}\",\"status\":\"{status}\",\"origin\":\"{origin}\",\"subscription_id\":{sub}}}";
    }

    private static string AdjustmentData(string action, string status, string type = "full", string? subscriptionId = Sub)
    {
        var sub = subscriptionId is null ? "null" : $"\"{subscriptionId}\"";
        return $"{{\"id\":\"{Adj}\",\"action\":\"{action}\",\"status\":\"{status}\",\"type\":\"{type}\",\"transaction_id\":\"{Txn}\",\"subscription_id\":{sub}}}";
    }

    // Subscription events

    [Theory]
    [InlineData("subscription.created", NotificationKind.Unknown)]
    [InlineData("subscription.activated", NotificationKind.SubscriptionPurchased)]
    [InlineData("subscription.trialing", NotificationKind.SubscriptionPurchased)]
    [InlineData("subscription.imported", NotificationKind.Migration)]
    [InlineData("subscription.updated", NotificationKind.SubscriptionUpdated)]
    [InlineData("subscription.past_due", NotificationKind.SubscriptionOnHold)]
    [InlineData("subscription.paused", NotificationKind.SubscriptionPaused)]
    [InlineData("subscription.resumed", NotificationKind.SubscriptionRecovered)]
    [InlineData("subscription.canceled", NotificationKind.SubscriptionExpired)]
    [InlineData("subscription.something_new", NotificationKind.Unknown)]
    public void Subscription_events(string type, NotificationKind expected)
    {
        var notification = Parse(type, SubscriptionData());

        Assert.Equal(expected, notification.Kind);
        Assert.Equal(type, notification.RawType);
        Assert.Equal("subscription", notification.EntityType);
        Assert.Equal(Sub, notification.EntityId);
        Assert.Equal(Sub, notification.SubscriptionId);
        Assert.Null(notification.TransactionId);
    }

    [Fact]
    public void Updated_with_a_scheduled_cancel_disables_renewal()
    {
        Assert.Equal(NotificationKind.SubscriptionRenewalDisabled, Parse("subscription.updated", SubscriptionData("cancel")).Kind);
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("resume")]
    public void Updated_with_another_scheduled_change_is_a_plain_update(string action)
    {
        Assert.Equal(NotificationKind.SubscriptionUpdated, Parse("subscription.updated", SubscriptionData(action)).Kind);
    }

    // Transaction events

    [Theory]
    [InlineData("subscription_recurring", Sub, NotificationKind.SubscriptionRenewed)]
    [InlineData("web", Sub, NotificationKind.Unknown)] // the first payment: subscription.activated reports the start
    [InlineData("api", Sub, NotificationKind.Unknown)]
    [InlineData("subscription_charge", Sub, NotificationKind.Unknown)]
    [InlineData("subscription_update", Sub, NotificationKind.Unknown)]
    [InlineData("subscription_payment_method_change", Sub, NotificationKind.Unknown)]
    [InlineData("web", null, NotificationKind.PurchaseCompleted)]
    [InlineData("api", null, NotificationKind.PurchaseCompleted)]
    public void Transaction_completed(string origin, string? subscriptionId, NotificationKind expected)
    {
        var notification = Parse("transaction.completed", TransactionData(origin, subscriptionId));

        Assert.Equal(expected, notification.Kind);
        Assert.Equal("transaction", notification.EntityType);
        Assert.Equal(Txn, notification.EntityId);
        Assert.Equal(Txn, notification.TransactionId);
        Assert.Equal(subscriptionId, notification.SubscriptionId);
        Assert.Equal(origin, notification.RawSubtype);
    }

    [Theory]
    [InlineData("transaction.past_due", Sub, NotificationKind.SubscriptionRenewalFailed)]
    [InlineData("transaction.past_due", null, NotificationKind.Unknown)]
    [InlineData("transaction.payment_failed", Sub, NotificationKind.SubscriptionRenewalFailed)]
    [InlineData("transaction.payment_failed", null, NotificationKind.PurchaseCanceled)]
    [InlineData("transaction.canceled", null, NotificationKind.PurchaseCanceled)]
    [InlineData("transaction.canceled", Sub, NotificationKind.PurchaseCanceled)]
    [InlineData("transaction.created", null, NotificationKind.Unknown)]
    [InlineData("transaction.ready", null, NotificationKind.Unknown)]
    [InlineData("transaction.billed", null, NotificationKind.Unknown)]
    [InlineData("transaction.paid", null, NotificationKind.Unknown)]
    [InlineData("transaction.updated", null, NotificationKind.Unknown)]
    [InlineData("transaction.revised", null, NotificationKind.Unknown)]
    public void Other_transaction_events(string type, string? subscriptionId, NotificationKind expected)
    {
        Assert.Equal(expected, Parse(type, TransactionData("web", subscriptionId, "past_due")).Kind);
    }

    // Adjustment events: the two rows that the design marked "verify" are checked against the Paddle
    // docs (adjustment actions and statuses) in the pull request.

    [Theory]
    [InlineData("adjustment.created", "refund", "approved", "full", NotificationKind.Refunded)]
    [InlineData("adjustment.updated", "refund", "approved", "full", NotificationKind.Refunded)]
    [InlineData("adjustment.created", "refund", "approved", "partial", NotificationKind.Unknown)]
    [InlineData("adjustment.updated", "refund", "rejected", "full", NotificationKind.RefundDeclined)]
    [InlineData("adjustment.updated", "refund", "rejected", "partial", NotificationKind.RefundDeclined)]
    [InlineData("adjustment.created", "refund", "pending_approval", "full", NotificationKind.Unknown)]
    [InlineData("adjustment.created", "chargeback", "approved", "full", NotificationKind.Refunded)]
    [InlineData("adjustment.created", "chargeback", "approved", "partial", NotificationKind.Refunded)]
    [InlineData("adjustment.updated", "chargeback", "reversed", "full", NotificationKind.Unknown)]
    [InlineData("adjustment.created", "chargeback_warning", "approved", "full", NotificationKind.RefundReviewRequested)]
    [InlineData("adjustment.updated", "chargeback_warning", "reversed", "full", NotificationKind.Unknown)]
    [InlineData("adjustment.created", "chargeback_reverse", "approved", "full", NotificationKind.RefundReversed)]
    [InlineData("adjustment.created", "chargeback_warning_reverse", "approved", "full", NotificationKind.RefundReversed)]
    [InlineData("adjustment.created", "credit", "approved", "full", NotificationKind.Unknown)]
    [InlineData("adjustment.created", "credit_reverse", "approved", "full", NotificationKind.Unknown)]
    [InlineData("adjustment.created", "something_new", "approved", "full", NotificationKind.Unknown)]
    public void Adjustment_events(string type, string action, string status, string adjustmentType, NotificationKind expected)
    {
        var notification = Parse(type, AdjustmentData(action, status, adjustmentType));

        Assert.Equal(expected, notification.Kind);
        Assert.Equal("adjustment", notification.EntityType);
        Assert.Equal(Adj, notification.EntityId);
        Assert.Equal(Txn, notification.TransactionId);
        Assert.Equal(Sub, notification.SubscriptionId);
        Assert.Equal(action, notification.RawSubtype);
    }

    [Fact]
    public void Adjustment_of_a_one_time_transaction_has_no_subscription()
    {
        var notification = Parse("adjustment.created", AdjustmentData("refund", "approved", subscriptionId: null));

        Assert.Equal(NotificationKind.Refunded, notification.Kind);
        Assert.Null(notification.SubscriptionId);
    }

    // Envelope

    [Fact]
    public void Common_fields()
    {
        var notification = Parse("subscription.activated", SubscriptionData());

        Assert.Equal(Store.Paddle, notification.Store);
        Assert.Equal(PaddleWebhook.EventId, notification.NotificationId);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 9, 59, 58, TimeSpan.Zero).AddTicks(1234560), notification.SentAt);
        Assert.Equal(StoreEnvironment.Sandbox, notification.Environment);
    }

    [Fact]
    public void Environment_follows_the_options()
    {
        hook.Options.Environment = StoreEnvironment.Production;

        Assert.Equal(StoreEnvironment.Production, Parse("subscription.activated", SubscriptionData()).Environment);
    }

    [Fact]
    public void Unknown_event_type_is_unknown_with_the_raw_type()
    {
        var notification = Parse("customer.created", "{\"id\":\"ctm_01hv8x4k2n3p5q6r7s8t9v0w1x\"}");

        Assert.Equal(NotificationKind.Unknown, notification.Kind);
        Assert.Equal("customer.created", notification.RawType);
        Assert.Equal("customer", notification.EntityType);
        Assert.Null(notification.SubscriptionId);
    }

    [Fact]
    public void Data_without_an_id_is_unknown()
    {
        var notification = Parse("subscription.activated", "{\"status\":\"active\"}");

        Assert.Equal(NotificationKind.Unknown, notification.Kind);
        Assert.Null(notification.EntityId);
    }

    [Fact]
    public void Referenced_ids_with_a_bad_shape_read_as_null()
    {
        var notification = Parse("transaction.completed", $"{{\"id\":\"{Txn}\",\"origin\":\"web\",\"subscription_id\":\"not an id\"}}");

        Assert.Null(notification.SubscriptionId);
        Assert.Equal(NotificationKind.PurchaseCompleted, notification.Kind);
    }

    [Fact]
    public void Fields_of_another_json_type_read_as_null()
    {
        var notification = Parse("subscription.updated", $"{{\"id\":\"{Sub}\",\"status\":5,\"scheduled_change\":\"x\"}}");

        Assert.Equal(NotificationKind.SubscriptionUpdated, notification.Kind);
    }

    // Behavior

    [Fact]
    public void Invalid_signature_throws_and_nothing_is_parsed()
    {
        var (body, _) = hook.Signed("subscription.activated", SubscriptionData());

        var e = Assert.Throws<SignatureVerificationException>(() => hook.Parser().Parse(body, PaddleWebhook.Header(PaddleWebhook.NewSecret(), body)));

        Assert.Equal(VerificationFailure.InvalidSignature, e.Failure);
        Assert.Empty(hook.ParserLog.Entries);
    }

    [Fact]
    public void Parse_logs_type_and_kind_only()
    {
        Parse("subscription.past_due", SubscriptionData());

        var entry = Assert.Single(hook.ParserLog.Entries);
        Assert.Equal(4001, entry.EventId.Id);
        Assert.Contains("subscription.past_due", entry.Message, StringComparison.Ordinal);
        Assert.Contains("SubscriptionOnHold", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Sub, entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(hook.Secret, entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Out_of_order_events_keep_their_own_time()
    {
        var older = Parse("subscription.paused", SubscriptionData());
        var body = PaddleWebhook.Event("subscription.resumed", SubscriptionData(), id: "evt_01hv8x4k2n3p5q6r7s8t9v0w1y", occurredAt: "2026-12-04T09:59:59Z");
        var newer = hook.Parser().Parse(body, hook.Header(body));

        Assert.True(newer.SentAt > older.SentAt);
        Assert.NotEqual(older.NotificationId, newer.NotificationId);
    }
}
