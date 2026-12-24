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

    private static string TrialData(string status, string? startedAt, string? firstBilledAt, bool trialDates)
    {
        var started = startedAt is null ? "null" : $"\"{startedAt}\"";
        var billed = firstBilledAt is null ? "null" : $"\"{firstBilledAt}\"";
        var item = trialDates
            ? "{\"status\":\"trialing\",\"trial_dates\":{\"starts_at\":\"2026-11-20T00:00:00Z\",\"ends_at\":\"2026-12-04T00:00:00Z\"}}"
            : "{\"status\":\"active\",\"trial_dates\":null}";
        return $"{{\"id\":\"{Sub}\",\"status\":\"{status}\",\"started_at\":{started},\"first_billed_at\":{billed},\"items\":[{item}]}}";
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

    // subscription.updated has no previous values, so a pending scheduled change would repeat on every
    // later update. The kind stays SubscriptionUpdated (a change: read the state); the level is exposed.
    [Theory]
    [InlineData("cancel")]
    [InlineData("pause")]
    [InlineData("resume")]
    [InlineData(null)]
    public void Updated_is_a_plain_update_and_exposes_the_scheduled_change(string? action)
    {
        var notification = Parse("subscription.updated", SubscriptionData(action));

        Assert.Equal(NotificationKind.SubscriptionUpdated, notification.Kind);
        Assert.Equal(action, notification.ScheduledChangeAction);
        Assert.Equal("active", notification.Status);
    }

    // subscription.activated also fires when a trial ends and Paddle has billed the customer (Paddle docs).
    [Theory]
    [InlineData("2026-12-04T10:00:00Z", "2026-12-04T10:00:00Z", false, NotificationKind.SubscriptionPurchased)] // no trial
    [InlineData("2026-12-04T10:00:00Z", "2026-12-04T10:00:07Z", false, NotificationKind.SubscriptionPurchased)] // same payment, seconds apart
    [InlineData("2026-11-20T10:00:00Z", "2026-12-04T10:00:00Z", false, NotificationKind.SubscriptionUpdated)] // billed after the trial
    [InlineData("2026-12-04T10:00:00Z", "2026-12-04T10:00:00Z", true, NotificationKind.SubscriptionUpdated)] // item has trial dates
    public void Activated_after_a_trial_is_not_a_second_start(string startedAt, string firstBilledAt, bool trialDates, NotificationKind expected)
    {
        var notification = Parse("subscription.activated", TrialData("active", startedAt, firstBilledAt, trialDates));

        Assert.Equal(expected, notification.Kind);
    }

    [Fact]
    public void Activated_without_dates_is_a_start()
    {
        Assert.Equal(NotificationKind.SubscriptionPurchased, Parse("subscription.activated", TrialData("active", null, null, false)).Kind);
    }

    [Fact]
    public void Trialing_is_the_start_of_a_trial_subscription()
    {
        var notification = Parse("subscription.trialing", TrialData("trialing", "2026-11-20T10:00:00Z", null, true));

        Assert.Equal(NotificationKind.SubscriptionPurchased, notification.Kind);
        Assert.Equal("trialing", notification.Status);
    }

    // Transaction events

    [Theory]
    [InlineData("subscription_recurring", Sub, NotificationKind.SubscriptionRenewed)]
    [InlineData("web", Sub, NotificationKind.Unknown)] // the first payment: subscription.activated reports the start
    [InlineData("api", Sub, NotificationKind.Unknown)]
    [InlineData("subscription_charge", Sub, NotificationKind.PurchaseCompleted)] // a one-off paid charge on a subscription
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
    [InlineData("adjustment.created", "chargeback", "approved", "partial", NotificationKind.Unknown)]
    [InlineData("adjustment.created", "chargeback", "something_new", "full", NotificationKind.Unknown)]
    [InlineData("adjustment.created", "refund", "something_new", "full", NotificationKind.Unknown)]
    [InlineData("adjustment.created", "refund", "approved", "something_new", NotificationKind.Unknown)]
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
        Assert.Equal(status, notification.Status);
        Assert.Equal(adjustmentType, notification.AdjustmentType);
    }

    // Created and updated can both carry "approved" for one adjustment, under different event IDs: the
    // idempotency key of a refund kind is EntityId (the adjustment ID) plus Kind, not the event ID.
    [Fact]
    public void Created_approved_then_updated_approved_share_the_entity_id()
    {
        var first = Parse("adjustment.created", AdjustmentData("refund", "approved"));
        var body = PaddleWebhook.Event("adjustment.updated", AdjustmentData("refund", "approved"), id: "evt_01hv8x4k2n3p5q6r7s8t9v0w1y");
        var second = hook.Parser().Parse(body, hook.Header(body));

        Assert.Equal(NotificationKind.Refunded, first.Kind);
        Assert.Equal(NotificationKind.Refunded, second.Kind);
        Assert.NotEqual(first.NotificationId, second.NotificationId);
        Assert.Equal(first.EntityId, second.EntityId);
        Assert.Equal(Adj, second.EntityId);
    }

    [Fact]
    public void Pending_then_approved_refund_share_the_entity_id_and_differ_in_kind()
    {
        var pending = Parse("adjustment.created", AdjustmentData("refund", "pending_approval"));
        var approved = Parse("adjustment.updated", AdjustmentData("refund", "approved"));

        Assert.Equal(NotificationKind.Unknown, pending.Kind);
        Assert.Equal("pending_approval", pending.Status);
        Assert.Equal(NotificationKind.Refunded, approved.Kind);
        Assert.Equal(pending.EntityId, approved.EntityId);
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

    [Theory]
    [InlineData("{not json")]
    [InlineData("{\"event_type\":\"a.b\",\"occurred_at\":\"2026-12-04T09:59:58Z\",\"data\":{}}")]
    [InlineData("{\"event_id\":\"evt_01hv8x4k2n\",\"event_type\":\"a.b\",\"occurred_at\":\"2026-12-04T09:59:58Z\"}")]
    public void Signed_but_malformed_body_is_malformed_data(string json)
    {
        var body = System.Text.Encoding.UTF8.GetBytes(json);

        var e = Assert.Throws<SignatureVerificationException>(() => hook.Parser().Parse(body, hook.Header(body)));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
        Assert.Empty(hook.ParserLog.Entries);
    }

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
