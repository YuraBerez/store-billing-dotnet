using System.Net;
using Microsoft.Extensions.Time.Testing;
using StoreBilling.Stripe.Tests.Fakes;
using static StoreBilling.Stripe.Tests.Fakes.StripeApi;

namespace StoreBilling.Stripe.Tests;

public sealed class StripeVerifierTests
{
    private readonly ListLogger<StripeVerifier> logger = new();

    private static PurchaseProof Proof(string token, string productId = "") => new(Store.Stripe, productId, token);

    private static string SubscriptionSession(string? reference = null, bool livemode = false) =>
        Session(clientReferenceId: reference, livemode: livemode);

    private static string PaymentSession(string? reference = null, string paymentIntent = "\"" + PaymentIntentId + "\"") =>
        Session("payment", clientReferenceId: reference, subscription: "null", paymentIntent: paymentIntent);

    // ---- proofs -------------------------------------------------------------------------------

    [Theory]
    [InlineData("pi_3QaBcD2eFgH3iJ4k")]
    [InlineData("in_1QaBcD2eFgH3iJ4k")]
    [InlineData("sub_")]
    [InlineData("sub_1Qa/x")]
    [InlineData("")]
    public async Task Subscription_proof_with_another_shape_is_malformed_without_a_call(string token)
    {
        var handler = FakeStripeHandler.Routes();

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(handler).VerifySubscriptionAsync(Proof(token)));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("sub_1QaBcD2eFgH3iJ4k")]
    [InlineData("ch_3QaBcD2eFgH3iJ4k")]
    public async Task Purchase_proof_with_another_shape_is_malformed_without_a_call(string token)
    {
        var handler = FakeStripeHandler.Routes();

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(handler).VerifyPurchaseAsync(Proof(token)));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Over_long_token_is_malformed()
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() =>
            Verifier(FakeStripeHandler.Routes()).VerifySubscriptionAsync(Proof("sub_" + new string('a', 252))));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Fact]
    public async Task Proof_for_another_store_is_a_configuration_error()
    {
        var verifier = Verifier(FakeStripeHandler.Routes());

        await Assert.ThrowsAsync<StoreConfigurationException>(() => verifier.VerifySubscriptionAsync(new PurchaseProof(Store.AppStore, "", SubscriptionId)));
        await Assert.ThrowsAsync<StoreConfigurationException>(() => verifier.AcknowledgeAsync(new PurchaseProof(Store.GooglePlay, "", SubscriptionId)));
    }

    [Fact]
    public async Task Acknowledge_is_a_no_op()
    {
        var handler = FakeStripeHandler.Routes();

        await Verifier(handler).AcknowledgeAsync(Proof(SubscriptionId));

        Assert.Empty(handler.Requests);
        Assert.Equal(Store.Stripe, Verifier(handler).Store);
    }

    // ---- subscriptions ------------------------------------------------------------------------

    [Fact]
    public async Task Subscription_by_id_with_metadata_token_makes_one_call()
    {
        var handler = FakeStripeHandler.Routes(("/v1/subscriptions/", Subscription(metadata: Metadata(MetadataToken))));

        var snapshot = await Verifier(handler).VerifySubscriptionAsync(Proof(SubscriptionId));

        Assert.Equal(SubscriptionId, snapshot.SubscriptionId);
        Assert.Equal(MetadataToken, snapshot.AccountToken);
        Assert.Equal(SubscriptionStatus.Active, snapshot.Status);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Subscription_by_session_reads_the_session_then_the_subscription()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/checkout/sessions/", SubscriptionSession(ReferenceToken)),
            ("/v1/subscriptions/", Subscription()));

        var snapshot = await Verifier(handler).VerifySubscriptionAsync(Proof(TestSessionId));

        Assert.Equal(SubscriptionId, snapshot.SubscriptionId);
        Assert.Equal(ReferenceToken, snapshot.AccountToken);
        Assert.Equal(
            ["/v1/checkout/sessions/cs_test_a1B2c3D4e5", "/v1/subscriptions/sub_1QaBcD2eFgH3iJ4k"],
            handler.Requests.Select(r => r.Uri.AbsolutePath));
    }

    [Fact]
    public async Task Payment_session_as_a_subscription_proof_is_malformed()
    {
        var handler = FakeStripeHandler.Routes(("/v1/checkout/sessions/", PaymentSession()));

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(handler).VerifySubscriptionAsync(Proof(TestSessionId)));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Open_session_without_a_subscription_is_session_incomplete()
    {
        var handler = FakeStripeHandler.Routes(("/v1/checkout/sessions/", Session(status: "open", paymentStatus: "unpaid", subscription: "null")));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Verifier(handler).VerifySubscriptionAsync(Proof(TestSessionId)));

        Assert.False(e.IsTransient);
        Assert.Equal("session_incomplete", e.ErrorCode);
    }

    [Fact]
    public async Task Live_object_with_a_test_key_is_not_accepted()
    {
        var handler = FakeStripeHandler.Routes(("/v1/subscriptions/", Subscription(livemode: true)));

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(handler).VerifySubscriptionAsync(Proof(SubscriptionId)));

        Assert.Equal(VerificationFailure.EnvironmentNotAccepted, e.Failure);
    }

    [Fact]
    public async Task Live_key_accepts_live_objects()
    {
        var handler = FakeStripeHandler.Routes(("/v1/subscriptions/", Subscription(livemode: true, metadata: Metadata(MetadataToken))));

        var snapshot = await Verifier(handler, Options(LiveKey)).VerifySubscriptionAsync(Proof(SubscriptionId));

        Assert.Equal(StoreEnvironment.Production, snapshot.Environment);
    }

    [Theory]
    [InlineData(ProductId)]
    [InlineData(PriceId)]
    [InlineData("")]
    public async Task Subscription_product_check_accepts_the_product_the_price_or_nothing(string productId)
    {
        var handler = FakeStripeHandler.Routes(("/v1/subscriptions/", Subscription(metadata: Metadata(MetadataToken))));

        var snapshot = await Verifier(handler).VerifySubscriptionAsync(Proof(SubscriptionId, productId));

        Assert.Equal(SubscriptionId, snapshot.SubscriptionId);
    }

    [Fact]
    public async Task Subscription_with_another_product_is_a_mismatch()
    {
        var handler = FakeStripeHandler.Routes(("/v1/subscriptions/", Subscription(metadata: Metadata(MetadataToken))));

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() =>
            Verifier(handler).VerifySubscriptionAsync(Proof(SubscriptionId, "prod_SomethingElse1")));

        Assert.Equal(VerificationFailure.ProductMismatch, e.Failure);
    }

    [Fact]
    public async Task Observed_at_is_the_time_before_the_subscription_call()
    {
        var clock = new FakeTimeProvider(StripeWebhook.Now);
        var handler = FakeStripeHandler.Routes(
            ("/v1/checkout/sessions/", SubscriptionSession(ReferenceToken)),
            ("/v1/subscriptions/", Subscription()));
        handler.OnRequest = _ => clock.Advance(TimeSpan.FromSeconds(10));

        var snapshot = await Verifier(handler, timeProvider: clock).VerifySubscriptionAsync(Proof(TestSessionId));

        // Session read: 0 → 10 s; the subscription read starts at 10 s and ends at 20 s.
        Assert.Equal(StripeWebhook.Now.AddSeconds(10), snapshot.ObservedAt);
    }

    // ---- account binding ----------------------------------------------------------------------

    [Fact]
    public async Task Without_metadata_the_session_lookup_gives_the_token()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/subscriptions/", Subscription()),
            ("/v1/checkout/sessions", SessionList(SubscriptionSession(ReferenceToken))));

        var snapshot = await Verifier(handler, logger: logger).VerifySubscriptionAsync(Proof(SubscriptionId));

        Assert.Equal(ReferenceToken, snapshot.AccountToken);
        Assert.Equal(2, handler.Requests.Count);
        Assert.True(logger.HasEvent(3002));
    }

    [Fact]
    public async Task Metadata_wins_over_a_different_reference_and_the_conflict_is_logged_without_values()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/checkout/sessions/", SubscriptionSession(ReferenceToken)),
            ("/v1/subscriptions/", Subscription(metadata: Metadata(MetadataToken))));

        var snapshot = await Verifier(handler, logger: logger).VerifySubscriptionAsync(Proof(TestSessionId));

        Assert.Equal(MetadataToken, snapshot.AccountToken);
        var entry = Assert.Single(logger.Entries, e => e.EventId.Id == 3001);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, entry.Level);
        Assert.DoesNotContain(MetadataToken, entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ReferenceToken, entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Equal_metadata_and_reference_log_no_conflict()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/checkout/sessions/", SubscriptionSession(MetadataToken)),
            ("/v1/subscriptions/", Subscription(metadata: Metadata(MetadataToken))));

        var snapshot = await Verifier(handler, logger: logger).VerifySubscriptionAsync(Proof(TestSessionId));

        Assert.Equal(MetadataToken, snapshot.AccountToken);
        Assert.False(logger.HasEvent(3001));
    }

    [Fact]
    public async Task Neither_metadata_nor_session_gives_no_token()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/subscriptions/", Subscription()),
            ("/v1/checkout/sessions", SessionList()));

        Assert.Null((await Verifier(handler).VerifySubscriptionAsync(Proof(SubscriptionId))).AccountToken);
    }

    [Fact]
    public async Task Custom_metadata_key_is_used()
    {
        var options = Options();
        options.AccountTokenMetadataKey = "user_id";
        var handler = FakeStripeHandler.Routes(("/v1/subscriptions/", Subscription(metadata: """{"user_id":"u-7","account_token":"other"}""")));

        Assert.Equal("u-7", (await Verifier(handler, options).VerifySubscriptionAsync(Proof(SubscriptionId))).AccountToken);
    }

    [Fact]
    public async Task Same_purchase_gives_the_same_token_through_every_proof()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/checkout/sessions/", SubscriptionSession(ReferenceToken)),
            ("/v1/checkout/sessions", SessionList(SubscriptionSession(ReferenceToken))),
            ("/v1/subscriptions/", Subscription()),
            ("/v1/subscriptions", $$"""{"object":"list","data":[{{Subscription()}}],"has_more":false}"""));
        var verifier = Verifier(handler);

        var bySubscription = await verifier.VerifySubscriptionAsync(Proof(SubscriptionId));
        var bySession = await verifier.VerifySubscriptionAsync(Proof(TestSessionId));
        var byList = await ToListAsync(verifier.ListSubscriptionsAsync(new StripeSubscriptionQuery()));

        Assert.Equal(ReferenceToken, bySubscription.AccountToken);
        Assert.Equal(ReferenceToken, bySession.AccountToken);
        Assert.Equal(ReferenceToken, Assert.Single(byList).AccountToken);
    }

    // ---- one-time purchases -------------------------------------------------------------------

    [Fact]
    public async Task Payment_by_id_with_metadata_makes_one_call()
    {
        var metadata = $$"""{"account_token":"{{MetadataToken}}","product_id":"{{ProductId}}","price_id":"{{PriceId}}"}""";
        var handler = FakeStripeHandler.Routes(("/v1/payment_intents/", PaymentIntent(metadata: metadata)));

        var snapshot = await Verifier(handler).VerifyPurchaseAsync(Proof(PaymentIntentId, ProductId));

        Assert.Equal(PaymentIntentId, snapshot.TransactionId);
        Assert.Equal(PurchaseState.Purchased, snapshot.State);
        Assert.Equal(MetadataToken, snapshot.AccountToken);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Payment_by_id_without_metadata_reads_its_session_once()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/payment_intents/", PaymentIntent()),
            ("/v1/checkout/sessions", SessionList(PaymentSession(ReferenceToken))));

        var snapshot = await Verifier(handler).VerifyPurchaseAsync(Proof(PaymentIntentId, PriceId));

        Assert.Equal(ReferenceToken, snapshot.AccountToken);
        Assert.Equal(ProductId, Assert.Single(snapshot.LineItems).ProductId);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Bare_payment_intent_without_a_session_looks_up_once()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/payment_intents/", PaymentIntent()),
            ("/v1/checkout/sessions", SessionList()));

        var snapshot = await Verifier(handler).VerifyPurchaseAsync(Proof(PaymentIntentId));

        Assert.Null(snapshot.AccountToken);
        Assert.Empty(snapshot.LineItems);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Payment_by_session_reads_the_session_then_the_payment_intent()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/checkout/sessions/", PaymentSession(ReferenceToken)),
            ("/v1/payment_intents/", PaymentIntent()));

        var snapshot = await Verifier(handler).VerifyPurchaseAsync(Proof(TestSessionId, ProductId));

        Assert.Equal(PaymentIntentId, snapshot.TransactionId);
        Assert.Equal(ReferenceToken, snapshot.AccountToken);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Subscription_session_as_a_purchase_proof_is_malformed()
    {
        var handler = FakeStripeHandler.Routes(("/v1/checkout/sessions/", SubscriptionSession()));

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(handler).VerifyPurchaseAsync(Proof(TestSessionId)));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Fact]
    public async Task Session_with_nothing_to_pay_is_keyed_by_the_session()
    {
        var clock = new FakeTimeProvider(StripeWebhook.Now);
        var handler = FakeStripeHandler.Routes(("/v1/checkout/sessions/", Session("payment", paymentStatus: "no_payment_required", subscription: "null", clientReferenceId: ReferenceToken)));
        handler.OnRequest = _ => clock.Advance(TimeSpan.FromSeconds(3));

        var snapshot = await Verifier(handler, timeProvider: clock).VerifyPurchaseAsync(Proof(TestSessionId, ProductId));

        Assert.Equal(TestSessionId, snapshot.TransactionId);
        Assert.Equal(PurchaseState.Purchased, snapshot.State);
        Assert.Equal(ReferenceToken, snapshot.AccountToken);
        Assert.Equal(StripeWebhook.Now, snapshot.ObservedAt);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Disputes_are_read_only_for_a_disputed_charge()
    {
        var metadata = $$"""{"account_token":"{{MetadataToken}}","product_id":"{{ProductId}}"}""";
        var handler = FakeStripeHandler.Routes(
            ("/v1/payment_intents/", PaymentIntent(latestCharge: Charge(disputed: true), metadata: metadata)),
            ("/v1/disputes", Disputes("lost")));

        var snapshot = await Verifier(handler).VerifyPurchaseAsync(Proof(PaymentIntentId));

        Assert.Equal(PurchaseState.Refunded, snapshot.State);
        Assert.Contains(handler.Requests, r => r.Uri.AbsolutePath == "/v1/disputes");
    }

    [Fact]
    public async Task Payment_with_another_product_is_a_mismatch()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/payment_intents/", PaymentIntent()),
            ("/v1/checkout/sessions", SessionList(PaymentSession())));

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() =>
            Verifier(handler).VerifyPurchaseAsync(Proof(PaymentIntentId, "prod_SomethingElse1")));

        Assert.Equal(VerificationFailure.ProductMismatch, e.Failure);
    }

    [Fact]
    public async Task Live_payment_with_a_test_key_is_not_accepted()
    {
        var handler = FakeStripeHandler.Routes(("/v1/payment_intents/", PaymentIntent(livemode: true)));

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(handler).VerifyPurchaseAsync(Proof(PaymentIntentId)));

        Assert.Equal(VerificationFailure.EnvironmentNotAccepted, e.Failure);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Observed_at_is_the_time_before_the_payment_intent_call()
    {
        var clock = new FakeTimeProvider(StripeWebhook.Now);
        var handler = FakeStripeHandler.Routes(
            ("/v1/checkout/sessions/", PaymentSession(ReferenceToken)),
            ("/v1/payment_intents/", PaymentIntent()));
        handler.OnRequest = _ => clock.Advance(TimeSpan.FromSeconds(10));

        var snapshot = await Verifier(handler, timeProvider: clock).VerifyPurchaseAsync(Proof(TestSessionId));

        Assert.Equal(StripeWebhook.Now.AddSeconds(10), snapshot.ObservedAt);
    }

    // ---- lists past the first page -----------------------------------------------------------

    private const string Product2 = "prod_QaBcD2eFgH3iJ4z";
    private const string Price2 = "price_1QaBcD2eFgH3iJ4z";
    private const string Product3 = "prod_QaBcD2eFgH3iJ4y";

    private static readonly string FirstLineItem = LineItem();
    private static readonly string SecondLineItem = LineItem(price: Price2, product: Product2, id: "li_1QaBcD2eFgH3iJ4z");
    private static readonly string ThirdLineItem = LineItem(price: "price_1QaBcD2eFgH3iJ4y", product: Product3, id: "li_1QaBcD2eFgH3iJ4y");

    /// <summary>Line item pages: after li_…4k the second item with more, after li_…4z the third item.</summary>
    private static string LineItemPage(string query) =>
        query.Contains("starting_after=li_1QaBcD2eFgH3iJ4z", StringComparison.Ordinal) ? Page(false, ThirdLineItem)
        : Page(true, SecondLineItem);

    [Fact]
    public async Task Payment_session_with_more_line_items_reads_every_page_before_the_product_check()
    {
        var clock = new FakeTimeProvider(StripeWebhook.Now);
        var handler = new FakeStripeHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = Uri.UnescapeDataString(request.RequestUri.Query);
            var body = path.EndsWith("/line_items", StringComparison.Ordinal) ? LineItemPage(query)
                : path.StartsWith("/v1/checkout/sessions/", StringComparison.Ordinal) ? Session("payment", subscription: "null", paymentIntent: $"\"{PaymentIntentId}\"", clientReferenceId: ReferenceToken, lineItems: FirstLineItem, lineItemsHaveMore: true)
                : PaymentIntent();
            return Task.FromResult(FakeStripeHandler.Json(HttpStatusCode.OK, body));
        });
        handler.OnRequest = _ => clock.Advance(TimeSpan.FromSeconds(10));

        var snapshot = await Verifier(handler, timeProvider: clock).VerifyPurchaseAsync(Proof(TestSessionId, Product3));

        Assert.Equal([ProductId, Product2, Product3], snapshot.LineItems.Select(i => i.ProductId));
        Assert.Equal(Price2, snapshot.LineItems[1].PlanId);
        Assert.Equal(
            [
                "/v1/checkout/sessions/cs_test_a1B2c3D4e5?expand[]=line_items",
                "/v1/checkout/sessions/cs_test_a1B2c3D4e5/line_items?limit=100&starting_after=li_1QaBcD2eFgH3iJ4k",
                "/v1/checkout/sessions/cs_test_a1B2c3D4e5/line_items?limit=100&starting_after=li_1QaBcD2eFgH3iJ4z",
                "/v1/payment_intents/pi_3QaBcD2eFgH3iJ4k?expand[]=latest_charge",
            ],
            handler.Requests.Select(r => r.Target));
        // ObservedAt: the time before the PaymentIntent request (3 calls of 10 s before it).
        Assert.Equal(StripeWebhook.Now.AddSeconds(30), snapshot.ObservedAt);
    }

    [Fact]
    public async Task Session_with_nothing_to_pay_and_more_line_items_keeps_observed_at_before_the_first_call()
    {
        var clock = new FakeTimeProvider(StripeWebhook.Now);
        var handler = new FakeStripeHandler((request, _) =>
        {
            var body = request.RequestUri!.AbsolutePath.EndsWith("/line_items", StringComparison.Ordinal)
                ? Page(false, SecondLineItem)
                : Session("payment", paymentStatus: "no_payment_required", subscription: "null", lineItems: FirstLineItem, lineItemsHaveMore: true);
            return Task.FromResult(FakeStripeHandler.Json(HttpStatusCode.OK, body));
        });
        handler.OnRequest = _ => clock.Advance(TimeSpan.FromSeconds(10));

        var snapshot = await Verifier(handler, timeProvider: clock).VerifyPurchaseAsync(Proof(TestSessionId, Price2));

        Assert.Equal([ProductId, Product2], snapshot.LineItems.Select(i => i.ProductId));
        Assert.Equal(StripeWebhook.Now, snapshot.ObservedAt);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Payment_by_id_reads_every_line_item_page_of_its_session()
    {
        var handler = new FakeStripeHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = path.EndsWith("/line_items", StringComparison.Ordinal) ? Page(false, SecondLineItem)
                : path == "/v1/checkout/sessions" ? SessionList(Session("payment", subscription: "null", paymentIntent: $"\"{PaymentIntentId}\"", lineItems: FirstLineItem, lineItemsHaveMore: true))
                : PaymentIntent();
            return Task.FromResult(FakeStripeHandler.Json(HttpStatusCode.OK, body));
        });

        var snapshot = await Verifier(handler).VerifyPurchaseAsync(Proof(PaymentIntentId, Product2));

        Assert.Equal([ProductId, Product2], snapshot.LineItems.Select(i => i.ProductId));
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Line_items_without_more_make_no_extra_call()
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/checkout/sessions/", PaymentSession(ReferenceToken)),
            ("/v1/payment_intents/", PaymentIntent()));

        await Verifier(handler).VerifyPurchaseAsync(Proof(TestSessionId));

        Assert.DoesNotContain(handler.Requests, r => r.Uri.AbsolutePath.EndsWith("/line_items", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Line_item_paging_stops_on_an_empty_page()
    {
        var handler = new FakeStripeHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = path.EndsWith("/line_items", StringComparison.Ordinal) ? Page(true)
                : path.StartsWith("/v1/checkout/sessions/", StringComparison.Ordinal) ? Session("payment", subscription: "null", paymentIntent: $"\"{PaymentIntentId}\"", lineItems: FirstLineItem, lineItemsHaveMore: true)
                : PaymentIntent();
            return Task.FromResult(FakeStripeHandler.Json(HttpStatusCode.OK, body));
        });

        var snapshot = await Verifier(handler).VerifyPurchaseAsync(Proof(TestSessionId));

        Assert.Single(snapshot.LineItems);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Subscription_with_more_items_reads_every_page_before_the_product_check()
    {
        var second = Item(price: Price2, product: Product2, periodEnd: PeriodEnd + 900, id: "si_QaBcD2eFgH3iJ4z");
        var handler = new FakeStripeHandler((request, _) =>
        {
            var body = request.RequestUri!.AbsolutePath == "/v1/subscription_items"
                ? Page(false, second)
                : Subscription(metadata: Metadata(MetadataToken), itemsHaveMore: true);
            return Task.FromResult(FakeStripeHandler.Json(HttpStatusCode.OK, body));
        });

        var snapshot = await Verifier(handler).VerifySubscriptionAsync(Proof(SubscriptionId, Price2));

        Assert.Equal([ProductId, Product2], snapshot.ProductIds);
        Assert.Equal(At(PeriodEnd + 900), snapshot.ExpiresAt);
        Assert.Equal(
            "/v1/subscription_items?subscription=sub_1QaBcD2eFgH3iJ4k&limit=100&starting_after=si_QaBcD2eFgH3iJ4",
            handler.Requests[1].Target);
    }

    [Fact]
    public async Task Listed_subscriptions_with_more_items_read_every_page()
    {
        var second = Item(price: Price2, product: Product2, id: "si_QaBcD2eFgH3iJ4z");
        var handler = new FakeStripeHandler((request, _) =>
        {
            var body = request.RequestUri!.AbsolutePath == "/v1/subscription_items"
                ? Page(false, second)
                : Page(false, Subscription(metadata: Metadata(MetadataToken), itemsHaveMore: true));
            return Task.FromResult(FakeStripeHandler.Json(HttpStatusCode.OK, body));
        });

        var snapshot = Assert.Single(await ToListAsync(Verifier(handler).ListSubscriptionsAsync(new StripeSubscriptionQuery())));

        Assert.Equal([ProductId, Product2], snapshot.ProductIds);
    }

    // ---- reconciliation -----------------------------------------------------------------------

    [Fact]
    public async Task List_pages_with_the_last_id_and_sets_observed_at_per_page()
    {
        var clock = new FakeTimeProvider(StripeWebhook.Now);
        var handler = new FakeStripeHandler((request, _) =>
        {
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            var body = query.Contains("starting_after", StringComparison.Ordinal)
                ? $$"""{"object":"list","data":[{{Subscription(id: "sub_1QaBcD2eFgH3iJ4c", metadata: Metadata("c"))}}],"has_more":false}"""
                : $$"""{"object":"list","data":[{{Subscription(id: "sub_1QaBcD2eFgH3iJ4a", metadata: Metadata("a"))}},{{Subscription(id: "sub_1QaBcD2eFgH3iJ4b", metadata: Metadata("b"))}}],"has_more":true}""";
            return Task.FromResult(FakeStripeHandler.Json(HttpStatusCode.OK, body));
        });
        handler.OnRequest = _ => clock.Advance(TimeSpan.FromSeconds(5));

        var snapshots = await ToListAsync(Verifier(handler, timeProvider: clock).ListSubscriptionsAsync(new StripeSubscriptionQuery()));

        Assert.Equal(["a", "b", "c"], snapshots.Select(s => s.AccountToken));
        Assert.Equal(StripeWebhook.Now, snapshots[0].ObservedAt);
        Assert.Equal(StripeWebhook.Now.AddSeconds(5), snapshots[2].ObservedAt);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("starting_after=sub_1QaBcD2eFgH3iJ4b", handler.Requests[1].Target, StringComparison.Ordinal);
    }

    [Fact]
    public async Task List_stops_on_an_empty_page_even_if_more_is_claimed()
    {
        var handler = FakeStripeHandler.Routes(("/v1/subscriptions", """{"object":"list","data":[],"has_more":true}"""));

        Assert.Empty(await ToListAsync(Verifier(handler).ListSubscriptionsAsync(new StripeSubscriptionQuery())));
        Assert.Single(handler.Requests);
    }

    // ---- logging ------------------------------------------------------------------------------

    [Fact]
    public async Task No_log_or_exception_text_holds_the_key_metadata_or_reference()
    {
        var clientLogger = new ListLogger<StripeApiClient>();
        var options = Options();
        var handler = FakeStripeHandler.Routes(
            ("/v1/checkout/sessions/", SubscriptionSession(ReferenceToken)),
            ("/v1/subscriptions/", Subscription(metadata: Metadata(MetadataToken))));
        var verifier = new StripeVerifier(
            Client(handler, options, logger: clientLogger),
            Microsoft.Extensions.Options.Options.Create(options),
            logger);

        await verifier.VerifySubscriptionAsync(Proof(TestSessionId));
        var failing = new StripeVerifier(
            Client(FakeStripeHandler.Always(FakeStripeHandler.Error(HttpStatusCode.Unauthorized, null)), options, logger: clientLogger),
            Microsoft.Extensions.Options.Options.Create(options),
            logger);
        var e = await Assert.ThrowsAsync<StoreApiException>(() => failing.VerifySubscriptionAsync(Proof(SubscriptionId)));

        var texts = logger.Entries.Select(x => x.Message).Concat(clientLogger.Entries.Select(x => x.Message)).Append(e.Message).ToArray();
        Assert.NotEmpty(clientLogger.Entries);
        foreach (var secret in new[] { options.SecretKey, options.WebhookSecrets[0], MetadataToken, ReferenceToken, SubscriptionId, TestSessionId, CustomerId })
        {
            Assert.All(texts, t => Assert.DoesNotContain(secret, t, StringComparison.Ordinal));
        }
    }

    private static async Task<List<T>> ToListAsync<T>(IAsyncEnumerable<T> source)
    {
        var list = new List<T>();
        await foreach (var item in source)
        {
            list.Add(item);
        }

        return list;
    }
}
