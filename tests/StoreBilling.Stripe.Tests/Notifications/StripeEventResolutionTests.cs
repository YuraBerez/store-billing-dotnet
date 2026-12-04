using System.Net;
using System.Text;
using StoreBilling.Stripe.Tests.Fakes;
using static StoreBilling.Stripe.Tests.Fakes.StripeApi;

namespace StoreBilling.Stripe.Tests.Notifications;

/// <summary>The worker path: GetEventAsync reads the event, then the fresh state; ListEventsAsync for recovery.</summary>
public sealed class StripeEventResolutionTests
{
    private const string EventId = StripeWebhook.EventId;
    private const string InvoicePaymentId = "inpay_1QaBcD2eFgH3iJ4k";

    private readonly StripeWebhook hook = new();

    private static string Event(string type, string dataObject, string? previous = null, string id = EventId) =>
        Encoding.UTF8.GetString(StripeWebhook.Event(type, dataObject, previous, id: id));

    private static string ChargeObject() =>
        $$"""{"id":"{{ChargeId}}","object":"charge","amount":1999,"amount_refunded":1999,"refunded":true,"payment_intent":"{{PaymentIntentId}}"}""";

    private static string DisputeObject(string status) =>
        $$"""{"id":"{{DisputeId}}","object":"dispute","status":"{{status}}","charge":"{{ChargeId}}","payment_intent":"{{PaymentIntentId}}"}""";

    private static string InvoiceObject(bool withSubscription = true) => withSubscription
        ? $$"""{"id":"{{InvoiceId}}","object":"invoice","billing_reason":"subscription_cycle","parent":{"type":"subscription_details","subscription_details":{"subscription":"{{SubscriptionId}}"} } }"""
        : $$"""{"id":"{{InvoiceId}}","object":"invoice","billing_reason":"manual","parent":null}""";

    private static string CheckoutObject(string mode, string? subscription, string? paymentIntent, string paymentStatus = "paid") =>
        $$"""{"id":"{{TestSessionId}}","object":"checkout.session","mode":"{{mode}}","status":"complete","payment_status":"{{paymentStatus}}","subscription":{{Q(subscription)}},"payment_intent":{{Q(paymentIntent)}}}""";

    private static string Q(string? value) => value is null ? "null" : $"\"{value}\"";

    /// <summary>An invoice payment list as <c>GET /v1/invoice_payments?expand[]=data.invoice</c> returns it.</summary>
    private static string InvoicePayments(bool forSubscription = true) =>
        $$"""
        {"object":"list","data":[{"id":"{{InvoicePaymentId}}","object":"invoice_payment","amount_paid":999,"currency":"usd","is_default":true,"status":"paid",
          "invoice":{"id":"{{InvoiceId}}","object":"invoice","status":"paid","parent":{{(forSubscription
              ? $$"""{"type":"subscription_details","subscription_details":{"subscription":"{{SubscriptionId}}","metadata":{} } }"""
              : "null")}} },
          "payment":{"type":"payment_intent","payment_intent":"{{PaymentIntentId}}"},"livemode":false}],"has_more":false,"url":"/v1/invoice_payments"}
        """;

    private static string EmptyList() => """{"object":"list","data":[],"has_more":false}""";

    private static string PaidPaymentIntent(bool fullyRefunded = false, bool disputed = false) =>
        PaymentIntent(
            latestCharge: Charge(amountRefunded: fullyRefunded ? 1999 : 500, refunded: fullyRefunded, disputed: disputed),
            metadata: $$"""{"account_token":"{{MetadataToken}}","product_id":"{{ProductId}}"}""");

    private StripeNotification Get(params (string PathPrefix, string Json)[] routes) =>
        GetAsync(FakeStripeHandler.Routes(routes)).GetAwaiter().GetResult();

    private Task<StripeNotification> GetAsync(FakeStripeHandler handler) => hook.Parser(handler).GetEventAsync(EventId);

    [Fact]
    public async Task Subscription_event_reads_the_event_then_the_fresh_subscription()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/events/", Event("customer.subscription.updated", StripeWebhook.Subscription("past_due"), """{"status":"active"}""")),
            ("/v1/subscriptions/", Subscription("active", metadata: Metadata(MetadataToken))));

        var notification = await GetAsync(handler);

        Assert.Equal(EventId, notification.NotificationId);
        Assert.Equal(NotificationKind.SubscriptionRenewalFailed, notification.Kind);
        Assert.Equal("customer.subscription.updated", notification.RawType);
        Assert.Equal(SubscriptionId, notification.SubscriptionId);
        var subscription = Assert.IsType<SubscriptionSnapshot>(notification.Subscription);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(MetadataToken, subscription.AccountToken);
        Assert.Equal(StripeWebhook.Now, subscription.ObservedAt);
        Assert.Null(notification.Purchase);
        Assert.Equal(
            [$"/v1/events/{EventId}", $"/v1/subscriptions/{SubscriptionId}?expand[]=latest_invoice"],
            handler.Requests.Select(r => r.Target));
    }

    [Fact]
    public async Task Observed_at_is_the_time_before_the_state_call()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/events/", Event("customer.subscription.created", StripeWebhook.Subscription())),
            ("/v1/subscriptions/", Subscription(metadata: Metadata(MetadataToken))));
        handler.OnRequest = _ => hook.Clock.Advance(TimeSpan.FromSeconds(3));

        var notification = await GetAsync(handler);

        // The event read moves the clock by 3 s; the subscription read starts after that.
        Assert.Equal(StripeWebhook.Now.AddSeconds(3), notification.Subscription!.ObservedAt);
    }

    [Theory]
    [InlineData("invoice.paid")]
    [InlineData("invoice.payment_failed")]
    [InlineData("invoice.payment_action_required")]
    public void Invoice_event_reads_the_subscription_of_the_invoice(string type)
    {
        var notification = Get(
            ("/v1/events/", Event(type, InvoiceObject())),
            ("/v1/subscriptions/", Subscription(metadata: Metadata(MetadataToken))));

        Assert.Equal(SubscriptionId, notification.SubscriptionId);
        Assert.Equal(SubscriptionId, notification.Subscription!.SubscriptionId);
    }

    [Fact]
    public async Task Invoice_without_a_subscription_has_no_state()
    {
        var handler = FakeStripeHandler.Routes(("/v1/events/", Event("invoice.paid", InvoiceObject(withSubscription: false))));

        var notification = await GetAsync(handler);

        Assert.Null(notification.Subscription);
        Assert.Null(notification.Purchase);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void Subscription_checkout_reads_the_subscription()
    {
        var notification = Get(
            ("/v1/events/", Event("checkout.session.completed", CheckoutObject("subscription", SubscriptionId, null))),
            ("/v1/subscriptions/", Subscription(metadata: Metadata(MetadataToken))));

        Assert.Equal(NotificationKind.SubscriptionPurchased, notification.Kind);
        Assert.Equal(SubscriptionStatus.Active, notification.Subscription!.Status);
    }

    [Theory]
    [InlineData("checkout.session.completed", "paid", NotificationKind.PurchaseCompleted)]
    [InlineData("checkout.session.completed", "unpaid", NotificationKind.Unknown)]
    [InlineData("checkout.session.async_payment_succeeded", "paid", NotificationKind.PurchaseCompleted)]
    [InlineData("checkout.session.async_payment_failed", "unpaid", NotificationKind.PurchaseCanceled)]
    public void Payment_checkout_reads_the_payment(string type, string paymentStatus, NotificationKind kind)
    {
        var notification = Get(
            ("/v1/events/", Event(type, CheckoutObject("payment", null, PaymentIntentId, paymentStatus))),
            ("/v1/payment_intents/", PaidPaymentIntent()),
            ("/v1/checkout/sessions", SessionList(Session("payment", subscription: "null", paymentIntent: $"\"{PaymentIntentId}\"", clientReferenceId: ReferenceToken))));

        Assert.Equal(kind, notification.Kind);
        var purchase = Assert.IsType<PurchaseSnapshot>(notification.Purchase);
        Assert.Equal(PaymentIntentId, purchase.TransactionId);
        Assert.Equal(MetadataToken, purchase.AccountToken);
        Assert.Null(notification.Subscription);
    }

    [Fact]
    public async Task Payment_checkout_without_a_payment_intent_reads_the_session()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/events/", Event("checkout.session.completed", CheckoutObject("payment", null, null, "no_payment_required"))),
            ("/v1/checkout/sessions/", Session("payment", paymentStatus: "no_payment_required", subscription: "null", clientReferenceId: ReferenceToken)));

        var notification = await GetAsync(handler);

        Assert.Equal(TestSessionId, notification.Purchase!.TransactionId);
        Assert.Equal(PurchaseState.Purchased, notification.Purchase.State);
        Assert.Equal(ReferenceToken, notification.Purchase.AccountToken);
    }

    [Fact]
    public async Task Setup_checkout_has_no_state()
    {
        var handler = FakeStripeHandler.Routes(("/v1/events/", Event("checkout.session.completed", CheckoutObject("setup", null, null, "no_payment_required"))));

        var notification = await GetAsync(handler);

        Assert.Null(notification.Subscription);
        Assert.Null(notification.Purchase);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("payment_intent.succeeded", NotificationKind.PurchaseCompleted)]
    [InlineData("payment_intent.payment_failed", NotificationKind.PurchaseCanceled)]
    [InlineData("payment_intent.canceled", NotificationKind.PurchaseCanceled)]
    public void Payment_intent_event_reads_the_payment(string type, NotificationKind kind)
    {
        var notification = Get(
            ("/v1/events/", Event(type, PaymentIntent())),
            ("/v1/checkout/sessions", EmptyList()),
            ("/v1/invoice_payments", EmptyList()),
            ("/v1/payment_intents/", PaidPaymentIntent()));

        Assert.Equal(kind, notification.Kind);
        Assert.Equal(PurchaseState.Purchased, notification.Purchase!.State);
        Assert.Null(notification.Subscription);
    }

    [Fact]
    public async Task Renewal_payment_of_a_subscription_gives_the_subscription_and_no_purchase()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/events/", Event("payment_intent.succeeded", PaymentIntent())),
            ("/v1/checkout/sessions", EmptyList()),
            ("/v1/invoice_payments", InvoicePayments()),
            ("/v1/subscriptions/", Subscription(metadata: Metadata(MetadataToken))));

        var notification = await GetAsync(handler);

        Assert.Equal(NotificationKind.PurchaseCompleted, notification.Kind);
        Assert.Null(notification.Purchase);
        Assert.Equal(SubscriptionId, notification.SubscriptionId);
        Assert.Equal(SubscriptionStatus.Active, notification.Subscription!.Status);
        Assert.DoesNotContain(handler.Requests, r => r.Uri.AbsolutePath.StartsWith("/v1/payment_intents", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Payment_of_a_checkout_payment_session_is_a_purchase_without_the_invoice_lookup()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/events/", Event("payment_intent.succeeded", PaymentIntent())),
            ("/v1/checkout/sessions", SessionList(Session("payment", subscription: "null", paymentIntent: $"\"{PaymentIntentId}\""))),
            ("/v1/payment_intents/", PaidPaymentIntent()));

        var notification = await GetAsync(handler);

        Assert.Equal(PurchaseState.Purchased, notification.Purchase!.State);
        Assert.DoesNotContain(handler.Requests, r => r.Uri.AbsolutePath.StartsWith("/v1/invoice_payments", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Refund_of_a_bare_payment_gives_a_refunded_purchase()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/events/", Event("charge.refunded", ChargeObject())),
            ("/v1/checkout/sessions", EmptyList()),
            ("/v1/invoice_payments", EmptyList()),
            ("/v1/payment_intents/", PaidPaymentIntent(fullyRefunded: true)));

        var notification = await GetAsync(handler);

        Assert.Equal(NotificationKind.Refunded, notification.Kind);
        Assert.Equal(PaymentIntentId, notification.PaymentIntentId);
        Assert.Equal(PurchaseState.Refunded, notification.Purchase!.State);
        Assert.Equal(PaymentIntentId, notification.Purchase.TransactionId);
        Assert.Null(notification.Subscription);
        Assert.Contains(
            $"/v1/invoice_payments?payment[type]=payment_intent&payment[payment_intent]={PaymentIntentId}&limit=1&expand[]=data.invoice",
            handler.Requests.Select(r => r.Target));
    }

    [Fact]
    public async Task Partial_refund_of_a_one_time_payment_stays_purchased()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/events/", Event("charge.refunded", ChargeObject())),
            ("/v1/checkout/sessions", EmptyList()),
            ("/v1/invoice_payments", EmptyList()),
            ("/v1/payment_intents/", PaidPaymentIntent()));

        Assert.Equal(PurchaseState.Purchased, (await GetAsync(handler)).Purchase!.State);
    }

    [Fact]
    public async Task Refund_of_a_checkout_payment_skips_the_invoice_lookup()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/events/", Event("charge.refunded", ChargeObject())),
            ("/v1/checkout/sessions", SessionList(Session("payment", subscription: "null", paymentIntent: $"\"{PaymentIntentId}\""))),
            ("/v1/payment_intents/", PaidPaymentIntent(fullyRefunded: true)));

        var notification = await GetAsync(handler);

        Assert.Equal(PurchaseState.Refunded, notification.Purchase!.State);
        Assert.DoesNotContain(handler.Requests, r => r.Uri.AbsolutePath.StartsWith("/v1/invoice_payments", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Lost_dispute_of_a_one_time_payment_gives_a_refunded_purchase()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/events/", Event("charge.dispute.closed", DisputeObject("lost"))),
            ("/v1/checkout/sessions", EmptyList()),
            ("/v1/invoice_payments", EmptyList()),
            ("/v1/payment_intents/", PaidPaymentIntent(disputed: true)),
            ("/v1/disputes", Disputes("lost")));

        var notification = await GetAsync(handler);

        Assert.Equal(NotificationKind.Refunded, notification.Kind);
        Assert.Equal(PurchaseState.Refunded, notification.Purchase!.State);
    }

    [Theory]
    [InlineData("charge.refunded", true)]
    [InlineData("charge.dispute.closed", false)]
    [InlineData("charge.dispute.created", false)]
    [InlineData("refund.failed", false)]
    public async Task Refund_or_dispute_of_a_live_subscription_keeps_it_live(string type, bool isCharge)
    {
        var dataObject = isCharge ? ChargeObject()
            : type == "refund.failed" ? $$"""{"id":"{{StripeWebhook.RefundId}}","object":"refund","status":"failed","payment_intent":"{{PaymentIntentId}}"}"""
            : DisputeObject("lost");
        var handler = FakeStripeHandler.Routes(
            ("/v1/events/", Event(type, dataObject)),
            ("/v1/checkout/sessions", EmptyList()),
            ("/v1/invoice_payments", InvoicePayments()),
            ("/v1/subscriptions/", Subscription("active", metadata: Metadata(MetadataToken))));

        var notification = await GetAsync(handler);

        Assert.Equal(SubscriptionId, notification.SubscriptionId);
        Assert.Equal(PaymentIntentId, notification.PaymentIntentId);
        var subscription = Assert.IsType<SubscriptionSnapshot>(notification.Subscription);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(RevocationReason.None, subscription.RevocationReason);
        Assert.Null(notification.Purchase);
        // A live subscription needs no payment or dispute read.
        Assert.DoesNotContain(handler.Requests, r => r.Uri.AbsolutePath.StartsWith("/v1/payment_intents", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Requests, r => r.Uri.AbsolutePath.StartsWith("/v1/disputes", StringComparison.Ordinal));
    }

    [Fact]
    public void Full_refund_of_a_canceled_subscription_gives_refunded()
    {
        var notification = Get(
            ("/v1/events/", Event("charge.refunded", ChargeObject())),
            ("/v1/checkout/sessions", EmptyList()),
            ("/v1/invoice_payments", InvoicePayments()),
            ("/v1/subscriptions/", Subscription("canceled", endedAt: (Start + 3600).ToString(System.Globalization.CultureInfo.InvariantCulture), metadata: Metadata(MetadataToken))),
            ("/v1/payment_intents/", PaidPaymentIntent(fullyRefunded: true)));

        Assert.Equal(SubscriptionStatus.Refunded, notification.Subscription!.Status);
        Assert.Equal(RevocationReason.Other, notification.Subscription.RevocationReason);
        Assert.False(notification.Subscription.AutoRenews);
    }

    [Fact]
    public void Partial_refund_of_a_canceled_subscription_stays_expired()
    {
        var notification = Get(
            ("/v1/events/", Event("charge.refunded", ChargeObject())),
            ("/v1/checkout/sessions", EmptyList()),
            ("/v1/invoice_payments", InvoicePayments()),
            ("/v1/subscriptions/", Subscription("canceled", metadata: Metadata(MetadataToken))),
            ("/v1/payment_intents/", PaidPaymentIntent()));

        Assert.Equal(SubscriptionStatus.Expired, notification.Subscription!.Status);
        Assert.Equal(RevocationReason.None, notification.Subscription.RevocationReason);
    }

    [Theory]
    [InlineData("lost", SubscriptionStatus.Revoked, RevocationReason.Unknown)]
    [InlineData("won", SubscriptionStatus.Expired, RevocationReason.None)]
    public void Closed_dispute_of_an_ended_subscription(string status, SubscriptionStatus expected, RevocationReason reason)
    {
        var notification = Get(
            ("/v1/events/", Event("charge.dispute.closed", DisputeObject(status))),
            ("/v1/checkout/sessions", EmptyList()),
            ("/v1/invoice_payments", InvoicePayments()),
            ("/v1/subscriptions/", Subscription("incomplete_expired", metadata: Metadata(MetadataToken))),
            ("/v1/disputes", Disputes(status)));

        Assert.Equal(expected, notification.Subscription!.Status);
        Assert.Equal(reason, notification.Subscription.RevocationReason);
    }

    [Fact]
    public void Opened_dispute_of_an_ended_subscription_stays_expired()
    {
        var notification = Get(
            ("/v1/events/", Event("charge.dispute.created", DisputeObject("needs_response"))),
            ("/v1/checkout/sessions", EmptyList()),
            ("/v1/invoice_payments", InvoicePayments()),
            ("/v1/subscriptions/", Subscription("canceled", metadata: Metadata(MetadataToken))));

        Assert.Equal(NotificationKind.RefundReviewRequested, notification.Kind);
        Assert.Equal(SubscriptionStatus.Expired, notification.Subscription!.Status);
    }

    [Fact]
    public void Payment_of_a_one_off_invoice_is_a_purchase()
    {
        var notification = Get(
            ("/v1/events/", Event("charge.refunded", ChargeObject())),
            ("/v1/checkout/sessions", EmptyList()),
            ("/v1/invoice_payments", InvoicePayments(forSubscription: false)),
            ("/v1/payment_intents/", PaidPaymentIntent(fullyRefunded: true)));

        Assert.Null(notification.Subscription);
        Assert.Equal(PurchaseState.Refunded, notification.Purchase!.State);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Invoice_lookup_that_is_not_available_keeps_the_purchase_and_logs_4002(HttpStatusCode status)
    {
        var handler = new FakeStripeHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(
                path.StartsWith("/v1/events/", StringComparison.Ordinal) ? FakeStripeHandler.Json(HttpStatusCode.OK, Event("charge.refunded", ChargeObject()))
                : path.StartsWith("/v1/checkout/sessions", StringComparison.Ordinal) ? FakeStripeHandler.Json(HttpStatusCode.OK, EmptyList())
                : path.StartsWith("/v1/payment_intents/", StringComparison.Ordinal) ? FakeStripeHandler.Json(HttpStatusCode.OK, PaidPaymentIntent(fullyRefunded: true))
                : FakeStripeHandler.Error(status, status == HttpStatusCode.Forbidden ? null : "resource_missing", "invalid_request_error"));
        });

        var notification = await GetAsync(handler);

        // A refund of a one-time payment still ends access; only the subscription is not guessed.
        Assert.Null(notification.Subscription);
        Assert.Equal(PurchaseState.Refunded, notification.Purchase!.State);
        Assert.Equal(PaymentIntentId, notification.PaymentIntentId);
        var entry = Assert.Single(hook.ParserLog.Entries, e => e.EventId.Id == 4002);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, entry.Level);
        Assert.Contains(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture), entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(PaymentIntentId, entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(hook.Options.SecretKey, entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transient_invoice_lookup_error_is_thrown_for_a_worker_retry()
    {
        var handler = new FakeStripeHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(
                path.StartsWith("/v1/events/", StringComparison.Ordinal) ? FakeStripeHandler.Json(HttpStatusCode.OK, Event("charge.refunded", ChargeObject()))
                : path.StartsWith("/v1/checkout/sessions", StringComparison.Ordinal) ? FakeStripeHandler.Json(HttpStatusCode.OK, EmptyList())
                : FakeStripeHandler.Error(HttpStatusCode.InternalServerError, "api_error", "api_error"));
        });

        var e = await Assert.ThrowsAsync<StoreApiException>(() => GetAsync(handler));

        Assert.True(e.IsTransient);
        Assert.DoesNotContain(hook.ParserLog.Entries, x => x.EventId.Id == 4002);
    }

    [Theory]
    [InlineData("checkout.session.expired")]
    [InlineData("customer.updated")]
    [InlineData("charge.dispute.updated")]
    public async Task Unmapped_type_has_no_state(string type)
    {
        var handler = FakeStripeHandler.Routes(("/v1/events/", Event(type, CheckoutObject("payment", null, PaymentIntentId))));

        var notification = await GetAsync(handler);

        Assert.Equal(NotificationKind.Unknown, notification.Kind);
        Assert.Null(notification.Subscription);
        Assert.Null(notification.Purchase);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Object_without_an_id_has_no_state()
    {
        var handler = FakeStripeHandler.Routes(("/v1/events/", Event("invoice.paid", """{"object":"invoice","billing_reason":"upcoming"}""")));

        var notification = await GetAsync(handler);

        Assert.Null(notification.ObjectId);
        Assert.Null(notification.Subscription);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Refund_without_a_payment_intent_has_no_state()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/events/", Event("charge.refunded", $$"""{"id":"{{ChargeId}}","object":"charge","payment_intent":null}""")));

        var notification = await GetAsync(handler);

        Assert.Null(notification.Purchase);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Same_account_token_as_the_verifier()
    {
        var routes = new (string, string)[]
        {
            ("/v1/events/", Event("customer.subscription.created", StripeWebhook.Subscription())),
            ("/v1/subscriptions/", Subscription(metadata: "{}")),
            ("/v1/checkout/sessions", SessionList(Session(clientReferenceId: ReferenceToken))),
        };

        var fromEvent = await GetAsync(FakeStripeHandler.Routes(routes));
        var fromProof = await Verifier(FakeStripeHandler.Routes(routes), hook.Options)
            .VerifySubscriptionAsync(new PurchaseProof(Store.Stripe, "", SubscriptionId));

        Assert.Equal(ReferenceToken, fromEvent.Subscription!.AccountToken);
        Assert.Equal(fromProof.AccountToken, fromEvent.Subscription.AccountToken);
    }

    [Fact]
    public async Task Event_from_the_api_with_a_bad_body_is_a_non_transient_error()
    {
        var handler = FakeStripeHandler.Routes(("/v1/events/", """{"id":"evt_1QaBcD2eFgH3iJ4k","object":"event"}"""));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => GetAsync(handler));

        Assert.False(e.IsTransient);
    }

    [Fact]
    public async Task Event_id_is_checked_before_any_request()
    {
        var handler = FakeStripeHandler.Routes();

        await Assert.ThrowsAsync<ArgumentException>(() => hook.Parser(handler).GetEventAsync("evt_1/../x"));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Missing_event_is_a_non_transient_resource_missing_error()
    {
        var e = await Assert.ThrowsAsync<StoreApiException>(() => GetAsync(FakeStripeHandler.Routes()));

        Assert.False(e.IsTransient);
        Assert.Equal("resource_missing", e.ErrorCode);
    }

    [Fact]
    public async Task List_events_pages_and_returns_ids_without_state()
    {
        var since = StripeWebhook.Now.AddDays(-10);
        var calls = 0;
        var handler = new FakeStripeHandler((_, _) =>
        {
            calls++;
            var body = calls == 1
                ? $$"""{"object":"list","data":[{{Event("customer.subscription.updated", StripeWebhook.Subscription(), id: "evt_1QaBcD2eFgH3iJ4a")}},{{Event("invoice.paid", InvoiceObject(), id: "evt_1QaBcD2eFgH3iJ4b")}}],"has_more":true}"""
                : $$"""{"object":"list","data":[{{Event("charge.refunded", ChargeObject(), id: "evt_1QaBcD2eFgH3iJ4c")}}],"has_more":false}""";
            return Task.FromResult(FakeStripeHandler.Json(HttpStatusCode.OK, body));
        });

        var notifications = new List<StripeNotification>();
        await foreach (var notification in hook.Parser(handler).ListEventsAsync(since, ["invoice.paid", "charge.refunded"]))
        {
            notifications.Add(notification);
        }

        Assert.Equal(["evt_1QaBcD2eFgH3iJ4a", "evt_1QaBcD2eFgH3iJ4b", "evt_1QaBcD2eFgH3iJ4c"], notifications.Select(n => n.NotificationId));
        Assert.Equal(NotificationKind.Refunded, notifications[2].Kind);
        Assert.Equal(PaymentIntentId, notifications[2].PaymentIntentId);
        Assert.All(notifications, n => Assert.Null(n.Subscription));
        Assert.All(notifications, n => Assert.Null(n.Purchase));
        var gte = since.ToUnixTimeSeconds();
        Assert.Equal(
            [
                $"/v1/events?created[gte]={gte}&limit=100&types[]=invoice.paid&types[]=charge.refunded",
                $"/v1/events?created[gte]={gte}&limit=100&types[]=invoice.paid&types[]=charge.refunded&starting_after=evt_1QaBcD2eFgH3iJ4b",
            ],
            handler.Requests.Select(r => r.Target));
    }

    [Fact]
    public async Task List_events_without_types_sends_no_type_filter()
    {
        var handler = FakeStripeHandler.Routes(("/v1/events", EmptyList()));

        await foreach (var _ in hook.Parser(handler).ListEventsAsync(StripeWebhook.Now.AddDays(-1)))
        {
        }

        Assert.Equal($"/v1/events?created[gte]={StripeWebhook.Now.AddDays(-1).ToUnixTimeSeconds()}&limit=100", Assert.Single(handler.Requests).Target);
    }

    [Fact]
    public async Task List_events_rejects_bad_type_filters_before_any_request()
    {
        var handler = FakeStripeHandler.Routes();
        var parser = hook.Parser(handler);
        var tooMany = Enumerable.Range(0, 21).Select(i => $"type.{i}").ToArray();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (var _ in parser.ListEventsAsync(StripeWebhook.Now, tooMany))
            {
            }
        });
        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (var _ in parser.ListEventsAsync(StripeWebhook.Now, ["invoice.paid&limit=1"]))
            {
            }
        });
        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (var _ in parser.ListEventsAsync(StripeWebhook.Now, [""]))
            {
            }
        });
        // The types filter takes exact names only; Stripe allows * only in the single type filter.
        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (var _ in parser.ListEventsAsync(StripeWebhook.Now, ["invoice.*"]))
            {
            }
        });

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Invoice_payment_lookup_returns_null_for_an_empty_list()
    {
        var handler = FakeStripeHandler.Routes(("/v1/invoice_payments", EmptyList()));

        Assert.Null(await Client(handler, hook.Options).FindInvoicePaymentAsync(PaymentIntentId));
    }

    [Fact]
    public async Task Invoice_payment_reads_the_subscription_from_the_expanded_invoice()
    {
        var handler = FakeStripeHandler.Routes(("/v1/invoice_payments", InvoicePayments()));

        var payment = await Client(handler, hook.Options).FindInvoicePaymentAsync(PaymentIntentId);

        Assert.Equal(InvoicePaymentId, payment!.Id);
        Assert.Equal("paid", payment.Status);
        Assert.Equal(InvoiceId, payment.Invoice!.Id);
        Assert.Equal("subscription_details", payment.Invoice.Parent!.Type);
        Assert.Equal(SubscriptionId, payment.Invoice.Parent.SubscriptionDetails!.Subscription);
    }
}
