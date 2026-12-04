using StoreBilling.Stripe.Tests.Fakes;

namespace StoreBilling.Stripe.Tests.Notifications;

public sealed class StripeNotificationParserTests
{
    private const string Sub = StripeWebhook.SubscriptionId;
    private const string Pi = StripeWebhook.PaymentIntentId;

    private readonly StripeWebhook hook = new();

    private StripeNotification Parse(string type, string dataObject, string? previous = null)
    {
        var body = StripeWebhook.Event(type, dataObject, previous);
        return hook.Parser().Parse(body, hook.Header(body));
    }

    private static string Invoice(string? billingReason = "subscription_cycle") =>
        $$$"""{"id":"{{{StripeWebhook.InvoiceId}}}","object":"invoice","billing_reason":{{{(billingReason is null ? "null" : $"\"{billingReason}\"")}}},"customer":"{{{StripeWebhook.CustomerId}}}","parent":{"type":"subscription_details","subscription_details":{"subscription":"{{{Sub}}}"}} }""";

    private static string Session(string mode, string? subscription = null, string? paymentIntent = null, string paymentStatus = "paid") =>
        $$"""{"id":"{{StripeWebhook.SessionId}}","object":"checkout.session","mode":"{{mode}}","status":"complete","payment_status":"{{paymentStatus}}","client_reference_id":"user-0001","subscription":{{Quote(subscription)}},"payment_intent":{{Quote(paymentIntent)}}}""";

    private static string PaymentIntent(string status) =>
        $$$"""{"id":"{{{Pi}}}","object":"payment_intent","status":"{{{status}}}","amount":999,"currency":"usd","latest_charge":"{{{StripeWebhook.ChargeId}}}","metadata":{"account_token":"user-0001"}}""";

    private static string Charge() =>
        $$"""{"id":"{{StripeWebhook.ChargeId}}","object":"charge","amount":999,"amount_refunded":999,"refunded":true,"payment_intent":"{{Pi}}"}""";

    private static string Refund() =>
        $$"""{"id":"{{StripeWebhook.RefundId}}","object":"refund","status":"failed","charge":"{{StripeWebhook.ChargeId}}","payment_intent":"{{Pi}}"}""";

    private static string Dispute(string status) =>
        $$"""{"id":"{{StripeWebhook.DisputeId}}","object":"dispute","status":"{{status}}","charge":"{{StripeWebhook.ChargeId}}","payment_intent":"{{Pi}}"}""";

    private static string Quote(string? value) => value is null ? "null" : $"\"{value}\"";

    [Fact]
    public void Base_members_come_from_the_event()
    {
        var notification = Parse("customer.subscription.created", StripeWebhook.Subscription());

        Assert.Equal(Store.Stripe, notification.Store);
        Assert.Equal(StripeWebhook.EventId, notification.NotificationId);
        Assert.Equal("customer.subscription.created", notification.RawType);
        Assert.Null(notification.RawSubtype);
        Assert.Equal(StripeWebhook.Now.AddSeconds(-2), notification.SentAt);
        Assert.Equal(StoreEnvironment.Sandbox, notification.Environment);
        Assert.Equal("subscription", notification.ObjectType);
        Assert.Equal(Sub, notification.ObjectId);
        Assert.Equal(StripeWebhook.ApiVersion, notification.ApiVersion);
        Assert.Equal(Sub, notification.SubscriptionId);
        Assert.Null(notification.PaymentIntentId);
    }

    [Fact]
    public void Live_event_is_production()
    {
        var live = new StripeWebhook(live: true);
        var body = StripeWebhook.Event("customer.subscription.created", StripeWebhook.Subscription(), livemode: true);

        Assert.Equal(StoreEnvironment.Production, live.Parser().Parse(body, live.Header(body)).Environment);
    }

    [Theory]
    [InlineData("customer.subscription.created", NotificationKind.SubscriptionPurchased)]
    [InlineData("customer.subscription.deleted", NotificationKind.SubscriptionExpired)]
    [InlineData("customer.subscription.paused", NotificationKind.SubscriptionPaused)]
    [InlineData("customer.subscription.resumed", NotificationKind.SubscriptionRecovered)]
    [InlineData("customer.subscription.trial_will_end", NotificationKind.SubscriptionUpdated)]
    [InlineData("customer.subscription.updated", NotificationKind.SubscriptionUpdated)]
    public void Subscription_events(string type, NotificationKind kind)
    {
        var notification = Parse(type, StripeWebhook.Subscription());

        Assert.Equal(kind, notification.Kind);
        Assert.Equal(Sub, notification.SubscriptionId);
    }

    [Theory]
    [InlineData("past_due", "active", NotificationKind.SubscriptionRecovered)]
    [InlineData("unpaid", "active", NotificationKind.SubscriptionRecovered)]
    [InlineData("active", "past_due", NotificationKind.SubscriptionRenewalFailed)]
    [InlineData("past_due", "unpaid", NotificationKind.SubscriptionOnHold)]
    [InlineData("trialing", "active", NotificationKind.SubscriptionUpdated)]
    [InlineData("incomplete", "active", NotificationKind.SubscriptionUpdated)]
    public void Updated_status_change(string from, string to, NotificationKind kind)
    {
        var notification = Parse("customer.subscription.updated", StripeWebhook.Subscription(status: to), $$"""{"status":"{{from}}"}""");

        Assert.Equal(kind, notification.Kind);
    }

    [Theory]
    [InlineData(true, "null", """{"cancel_at_period_end":false}""", NotificationKind.SubscriptionRenewalDisabled)]
    [InlineData(false, "null", """{"cancel_at_period_end":true}""", NotificationKind.SubscriptionRenewalEnabled)]
    [InlineData(false, "1767520800", """{"cancel_at":null}""", NotificationKind.SubscriptionRenewalDisabled)]
    [InlineData(false, "null", """{"cancel_at":1767520800}""", NotificationKind.SubscriptionRenewalEnabled)]
    [InlineData(true, "1767520800", """{"cancel_at_period_end":false,"cancel_at":null,"canceled_at":null}""", NotificationKind.SubscriptionRenewalDisabled)]
    public void Updated_cancel_fields(bool cancelAtPeriodEnd, string cancelAt, string previous, NotificationKind kind)
    {
        var notification = Parse("customer.subscription.updated", StripeWebhook.Subscription(cancelAtPeriodEnd: cancelAtPeriodEnd, cancelAt: cancelAt), previous);

        Assert.Equal(kind, notification.Kind);
    }

    // The previous item as Stripe sends it since 2025-03-31.basil: the whole old items list.
    private static string PreviousItems(string price = "price_1QaBcD2eFgH3iJ4k", int quantity = 1, string priceJson = "") =>
        $$$"""{"items":{"object":"list","data":[{"id":"si_QaBcD2eFgH3iJ4","object":"subscription_item","current_period_start":1762250400,"current_period_end":1764842400,"price":{{{(priceJson.Length > 0 ? priceJson : $"{{\"id\":\"{price}\",\"object\":\"price\",\"product\":\"prod_QaBcD2eFgH3iJ4\"}}")}}},"quantity":{{{quantity}}}}],"has_more":false}, "latest_invoice":"in_1QaBcD2eFgH3iJ4j"}""";

    [Fact]
    public void Renewal_with_new_item_periods_and_the_same_price_is_not_a_plan_change()
    {
        var notification = Parse("customer.subscription.updated", StripeWebhook.Subscription(), PreviousItems());

        Assert.Equal(NotificationKind.SubscriptionUpdated, notification.Kind);
    }

    [Fact]
    public void Price_change_in_items_is_a_plan_change()
    {
        var notification = Parse("customer.subscription.updated", StripeWebhook.Subscription(), PreviousItems(price: "price_1QaBcD2eFgH3iJ4x"));

        Assert.Equal(NotificationKind.SubscriptionPlanChanged, notification.Kind);
    }

    [Fact]
    public void Quantity_change_in_items_is_a_plan_change()
    {
        var notification = Parse("customer.subscription.updated", StripeWebhook.Subscription(), PreviousItems(quantity: 3));

        Assert.Equal(NotificationKind.SubscriptionPlanChanged, notification.Kind);
    }

    [Fact]
    public void Price_as_an_id_string_is_compared_too()
    {
        var same = Parse("customer.subscription.updated", StripeWebhook.Subscription(), PreviousItems(priceJson: "\"price_1QaBcD2eFgH3iJ4k\""));
        var other = Parse("customer.subscription.updated", StripeWebhook.Subscription(), PreviousItems(priceJson: "\"price_1QaBcD2eFgH3iJ4x\""));

        Assert.Equal(NotificationKind.SubscriptionUpdated, same.Kind);
        Assert.Equal(NotificationKind.SubscriptionPlanChanged, other.Kind);
    }

    [Theory]
    [InlineData("""{"items":{"object":"list","data":[{"id":"si_QaBcD2eFgH3iJ4","current_period_end":1764842400}]}}""")]
    [InlineData("""{"items":{"object":"list"}}""")]
    [InlineData("""{"items":null}""")]
    public void Items_without_old_prices_are_not_a_plan_change(string previous)
    {
        var notification = Parse("customer.subscription.updated", StripeWebhook.Subscription(), previous);

        Assert.Equal(NotificationKind.SubscriptionUpdated, notification.Kind);
    }

    [Fact]
    public void Plan_field_is_used_when_an_item_has_no_price()
    {
        var notification = Parse(
            "customer.subscription.updated",
            StripeWebhook.Subscription(),
            """{"items":{"object":"list","data":[{"id":"si_QaBcD2eFgH3iJ4","plan":{"id":"price_1QaBcD2eFgH3iJ4x"},"quantity":1}]}}""");

        Assert.Equal(NotificationKind.SubscriptionPlanChanged, notification.Kind);
    }

    [Fact]
    public void Updated_status_wins_over_other_keys()
    {
        var notification = Parse("customer.subscription.updated", StripeWebhook.Subscription(status: "past_due"), """{"status":"active","items":{"object":"list","data":[]}}""");

        Assert.Equal(NotificationKind.SubscriptionRenewalFailed, notification.Kind);
    }

    [Fact]
    public void Updated_with_other_keys_only_is_a_generic_update()
    {
        var notification = Parse("customer.subscription.updated", StripeWebhook.Subscription(), """{"metadata":{},"default_payment_method":null}""");

        Assert.Equal(NotificationKind.SubscriptionUpdated, notification.Kind);
    }

    [Theory]
    [InlineData("subscription_create", NotificationKind.SubscriptionPurchased)]
    [InlineData("subscription_cycle", NotificationKind.SubscriptionRenewed)]
    [InlineData(null, NotificationKind.SubscriptionRenewed)]
    public void Invoice_paid(string? billingReason, NotificationKind kind)
    {
        var notification = Parse("invoice.paid", Invoice(billingReason));

        Assert.Equal(kind, notification.Kind);
        Assert.Equal(Sub, notification.SubscriptionId);
        Assert.Equal("invoice", notification.ObjectType);
        Assert.Equal(StripeWebhook.InvoiceId, notification.ObjectId);
    }

    [Theory]
    [InlineData("invoice.payment_failed")]
    [InlineData("invoice.payment_action_required")]
    public void Invoice_failures(string type)
    {
        var notification = Parse(type, Invoice());

        Assert.Equal(NotificationKind.SubscriptionRenewalFailed, notification.Kind);
        Assert.Equal(Sub, notification.SubscriptionId);
    }

    [Theory]
    [InlineData("checkout.session.completed", "subscription", NotificationKind.SubscriptionPurchased)]
    [InlineData("checkout.session.completed", "payment", NotificationKind.PurchaseCompleted)]
    [InlineData("checkout.session.completed", "setup", NotificationKind.Unknown)]
    [InlineData("checkout.session.async_payment_succeeded", "subscription", NotificationKind.SubscriptionPurchased)]
    [InlineData("checkout.session.async_payment_succeeded", "payment", NotificationKind.PurchaseCompleted)]
    [InlineData("checkout.session.async_payment_failed", "payment", NotificationKind.PurchaseCanceled)]
    [InlineData("checkout.session.async_payment_failed", "subscription", NotificationKind.SubscriptionRenewalFailed)]
    [InlineData("checkout.session.async_payment_failed", "setup", NotificationKind.Unknown)]
    [InlineData("checkout.session.expired", "payment", NotificationKind.Unknown)]
    public void Checkout_sessions(string type, string mode, NotificationKind kind)
    {
        var notification = Parse(type, Session(mode, mode == "subscription" ? Sub : null, mode == "payment" ? Pi : null));

        Assert.Equal(kind, notification.Kind);
        Assert.Equal(StripeWebhook.SessionId, notification.ObjectId);
        Assert.Equal(mode == "subscription" ? Sub : null, notification.SubscriptionId);
        Assert.Equal(mode == "payment" ? Pi : null, notification.PaymentIntentId);
    }

    [Theory]
    [InlineData("checkout.session.completed", "payment", "unpaid", NotificationKind.Unknown)]
    [InlineData("checkout.session.completed", "subscription", "unpaid", NotificationKind.Unknown)]
    [InlineData("checkout.session.completed", "payment", "no_payment_required", NotificationKind.PurchaseCompleted)]
    [InlineData("checkout.session.completed", "subscription", "no_payment_required", NotificationKind.SubscriptionPurchased)]
    [InlineData("checkout.session.async_payment_succeeded", "payment", "paid", NotificationKind.PurchaseCompleted)]
    [InlineData("checkout.session.async_payment_succeeded", "payment", "unpaid", NotificationKind.PurchaseCompleted)]
    [InlineData("checkout.session.async_payment_failed", "payment", "unpaid", NotificationKind.PurchaseCanceled)]
    public void Checkout_payment_status(string type, string mode, string paymentStatus, NotificationKind kind)
    {
        var notification = Parse(type, Session(mode, mode == "subscription" ? Sub : null, mode == "payment" ? Pi : null, paymentStatus));

        Assert.Equal(kind, notification.Kind);
    }

    [Fact]
    public void Invoice_upcoming_without_an_id_is_unknown_and_accepted()
    {
        var notification = Parse(
            "invoice.upcoming",
            $$"""{"object":"invoice","billing_reason":"upcoming","customer":"{{StripeWebhook.CustomerId}}","parent":{"type":"subscription_details","subscription_details":{"subscription":"{{Sub}}"} } }""");

        Assert.Equal(NotificationKind.Unknown, notification.Kind);
        Assert.Equal("invoice", notification.ObjectType);
        Assert.Null(notification.ObjectId);
        Assert.Equal(Sub, notification.SubscriptionId);
        Assert.Equal(StripeWebhook.EventId, notification.NotificationId);
    }

    [Fact]
    public void Mapped_type_without_an_object_id_is_unknown()
    {
        var notification = Parse("customer.subscription.updated", """{"object":"subscription","status":"active"}""");

        Assert.Equal(NotificationKind.Unknown, notification.Kind);
        Assert.Null(notification.SubscriptionId);
    }

    [Theory]
    [InlineData("payment_intent.succeeded", "succeeded", NotificationKind.PurchaseCompleted)]
    [InlineData("payment_intent.payment_failed", "requires_payment_method", NotificationKind.PurchaseCanceled)]
    [InlineData("payment_intent.canceled", "canceled", NotificationKind.PurchaseCanceled)]
    public void Payment_intents(string type, string status, NotificationKind kind)
    {
        var notification = Parse(type, PaymentIntent(status));

        Assert.Equal(kind, notification.Kind);
        Assert.Equal(Pi, notification.PaymentIntentId);
        Assert.Null(notification.SubscriptionId);
    }

    [Fact]
    public void Charge_refunded()
    {
        var notification = Parse("charge.refunded", Charge());

        Assert.Equal(NotificationKind.Refunded, notification.Kind);
        Assert.Equal(Pi, notification.PaymentIntentId);
        Assert.Equal(StripeWebhook.ChargeId, notification.ObjectId);
    }

    [Fact]
    public void Refund_failed()
    {
        var notification = Parse("refund.failed", Refund());

        Assert.Equal(NotificationKind.RefundReversed, notification.Kind);
        Assert.Equal(Pi, notification.PaymentIntentId);
    }

    [Theory]
    [InlineData("charge.dispute.created", "needs_response", NotificationKind.RefundReviewRequested)]
    [InlineData("charge.dispute.closed", "lost", NotificationKind.Refunded)]
    [InlineData("charge.dispute.closed", "won", NotificationKind.RefundDeclined)]
    [InlineData("charge.dispute.closed", "warning_closed", NotificationKind.RefundDeclined)]
    [InlineData("charge.dispute.closed", "prevented", NotificationKind.Unknown)]
    [InlineData("charge.dispute.updated", "under_review", NotificationKind.Unknown)]
    public void Disputes(string type, string status, NotificationKind kind)
    {
        var notification = Parse(type, Dispute(status));

        Assert.Equal(kind, notification.Kind);
        Assert.Equal(Pi, notification.PaymentIntentId);
    }

    [Theory]
    [InlineData("refund.created")]
    [InlineData("refund.updated")]
    [InlineData("invoice.created")]
    [InlineData("invoice.finalized")]
    [InlineData("customer.updated")]
    [InlineData("radar.early_fraud_warning.created")]
    [InlineData("v2.core.event_destination.ping")]
    public void Other_types_are_unknown_and_keep_the_raw_type(string type)
    {
        var notification = Parse(type, Refund());

        Assert.Equal(NotificationKind.Unknown, notification.Kind);
        Assert.Equal(type, notification.RawType);
    }

    [Fact]
    public void Parse_logs_4001_without_ids()
    {
        var notification = Parse("charge.refunded", Charge());

        var entry = Assert.Single(hook.ParserLog.Entries);
        Assert.Equal(4001, entry.EventId.Id);
        Assert.Contains("charge.refunded", entry.Message, StringComparison.Ordinal);
        Assert.Contains("Refunded", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Pi, entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(notification.NotificationId, entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_propagates_a_rejection()
    {
        var body = StripeWebhook.Event("charge.refunded", Charge());

        var e = Assert.Throws<SignatureVerificationException>(() => hook.Parser().Parse(body, StripeWebhook.Header(StripeWebhook.NewSecret(), body)));

        Assert.Equal(VerificationFailure.InvalidSignature, e.Failure);
        Assert.Empty(hook.ParserLog.Entries);
    }

    [Fact]
    public void Parser_rejects_null_dependencies()
    {
        var client = StripeApi.Client(FakeStripeHandler.Routes(), hook.Options);
        var verifier = StripeApi.Verifier(FakeStripeHandler.Routes(), hook.Options);
        Assert.Throws<ArgumentNullException>(() => new StripeNotificationParser(null!, client, verifier, hook.ParserLog));
        Assert.Throws<ArgumentNullException>(() => new StripeNotificationParser(hook.Verifier(), null!, verifier, hook.ParserLog));
        Assert.Throws<ArgumentNullException>(() => new StripeNotificationParser(hook.Verifier(), client, null!, hook.ParserLog));
        Assert.Throws<ArgumentNullException>(() => new StripeNotificationParser(hook.Verifier(), client, verifier, null!));
    }
}
