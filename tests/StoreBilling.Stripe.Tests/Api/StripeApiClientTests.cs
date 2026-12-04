using System.Net;
using StoreBilling.Stripe.Tests.Fakes;
using static StoreBilling.Stripe.Tests.Fakes.StripeApi;

namespace StoreBilling.Stripe.Tests.Api;

public sealed class StripeApiClientTests
{
    private readonly FakeStripeHandler handler = FakeStripeHandler.Routes(
        ("/v1/subscriptions", Subscription()),
        ("/v1/checkout/sessions/", Session()),
        ("/v1/checkout/sessions", SessionList(Session())),
        ("/v1/payment_intents/", PaymentIntent()),
        ("/v1/disputes", Disputes("lost")));

    [Fact]
    public async Task Every_request_is_a_get_with_the_key_the_pinned_version_and_no_idempotency_key()
    {
        var client = Client(handler);

        await client.GetSubscriptionAsync(SubscriptionId);
        await client.GetCheckoutSessionAsync(TestSessionId);
        await client.GetPaymentIntentAsync(PaymentIntentId);
        await client.ListDisputesAsync(PaymentIntentId);
        await client.FindCheckoutSessionAsync(SubscriptionId);

        Assert.Equal(5, handler.Requests.Count);
        Assert.All(handler.Requests, r =>
        {
            Assert.Equal(HttpMethod.Get, r.Method);
            Assert.Equal("https", r.Uri.Scheme);
            Assert.Equal("api.stripe.com", r.Uri.Host);
            Assert.Equal("Bearer " + TestKey, r.Headers["Authorization"]);
            Assert.Equal("2026-11-18.endive", r.Headers["Stripe-Version"]);
            Assert.Equal("application/json", r.Headers["Accept"]);
            Assert.StartsWith("StoreBilling.Stripe/", r.Headers["User-Agent"], StringComparison.Ordinal);
            Assert.False(r.Headers.ContainsKey("Idempotency-Key"));
        });
    }

    [Fact]
    public async Task Api_version_option_is_sent()
    {
        var options = Options();
        options.ApiVersion = "2026-10-28.endive";

        await Client(handler, options).GetSubscriptionAsync(SubscriptionId);

        Assert.Equal("2026-10-28.endive", handler.Requests[0].Headers["Stripe-Version"]);
    }

    [Fact]
    public async Task Requests_use_the_documented_paths_and_expansions()
    {
        var client = Client(handler);

        await client.GetSubscriptionAsync(SubscriptionId);
        await client.GetCheckoutSessionAsync(LiveSessionId);
        await client.GetPaymentIntentAsync(PaymentIntentId);
        await client.ListDisputesAsync(PaymentIntentId);
        await client.FindCheckoutSessionAsync(SubscriptionId);
        await client.FindCheckoutSessionAsync(PaymentIntentId);

        Assert.Equal(
            [
                "/v1/subscriptions/sub_1QaBcD2eFgH3iJ4k?expand[]=latest_invoice",
                "/v1/checkout/sessions/cs_live_a1B2c3D4e5?expand[]=line_items",
                "/v1/payment_intents/pi_3QaBcD2eFgH3iJ4k?expand[]=latest_charge",
                "/v1/disputes?payment_intent=pi_3QaBcD2eFgH3iJ4k&limit=100",
                "/v1/checkout/sessions?subscription=sub_1QaBcD2eFgH3iJ4k&limit=1&expand[]=data.line_items",
                "/v1/checkout/sessions?payment_intent=pi_3QaBcD2eFgH3iJ4k&limit=1&expand[]=data.line_items",
            ],
            handler.Requests.Select(r => r.Target));
    }

    [Fact]
    public async Task Line_item_and_subscription_item_pages_use_the_documented_paths()
    {
        var pages = FakeStripeHandler.Routes(
            ("/v1/checkout/sessions/", $$"""{"object":"list","data":[{{LineItem()}}],"has_more":true}"""),
            ("/v1/subscription_items", $$"""{"object":"list","data":[{{Item()}}],"has_more":false}"""));
        var client = Client(pages);

        var lineItems = await client.ListCheckoutSessionLineItemsAsync(TestSessionId);
        await client.ListCheckoutSessionLineItemsAsync(TestSessionId, "li_1QaBcD2eFgH3iJ4k");
        var items = await client.ListSubscriptionItemsAsync(SubscriptionId, "si_QaBcD2eFgH3iJ4");

        Assert.True(lineItems.HasMore);
        Assert.Equal(ProductId, Assert.Single(lineItems.Data!).Price!.Product);
        Assert.Equal(At(PeriodEnd), DateTimeOffset.FromUnixTimeSeconds(Assert.Single(items.Data!).CurrentPeriodEnd!.Value));
        Assert.Equal(
            [
                "/v1/checkout/sessions/cs_test_a1B2c3D4e5/line_items?limit=100",
                "/v1/checkout/sessions/cs_test_a1B2c3D4e5/line_items?limit=100&starting_after=li_1QaBcD2eFgH3iJ4k",
                "/v1/subscription_items?subscription=sub_1QaBcD2eFgH3iJ4k&limit=100&starting_after=si_QaBcD2eFgH3iJ4",
            ],
            pages.Requests.Select(r => r.Target));
    }

    [Fact]
    public async Task Page_cursor_must_be_a_stripe_id()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Client(handler).ListCheckoutSessionLineItemsAsync(TestSessionId, "li_1&limit=1"));
        await Assert.ThrowsAsync<ArgumentException>(() => Client(handler).ListSubscriptionItemsAsync(SubscriptionId, "../x"));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Subscription_list_sends_the_filters_and_the_cursor()
    {
        var list = FakeStripeHandler.Routes(("/v1/subscriptions", $$"""{"object":"list","data":[{{Subscription()}}],"has_more":true}"""));
        var query = new StripeSubscriptionQuery { CustomerId = CustomerId, CreatedAfter = At(Start) };

        var page = await Client(list).ListSubscriptionsAsync(query, startingAfter: "sub_1QaBcD2eFgH3iJ4a");

        Assert.True(page.HasMore);
        Assert.Equal(SubscriptionId, Assert.Single(page.Data!).Id);
        Assert.Equal(
            $"/v1/subscriptions?status=all&limit=100&expand[]=data.latest_invoice&customer={CustomerId}&created[gte]={Start}&starting_after=sub_1QaBcD2eFgH3iJ4a",
            list.Requests[0].Target);
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("")]
    [InlineData("all&customer=cus_x")]
    public async Task Subscription_list_rejects_an_unknown_status(string status)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Client(handler).ListSubscriptionsAsync(new StripeSubscriptionQuery { Status = status }));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("sub_1QaBcD2eFgH3iJ4k")]
    [InlineData("cs_test_a1B2c3D4e5")]
    [InlineData("cs_live_a1B2c3D4e5")]
    [InlineData("pi_3QaBcD2eFgH3iJ4k")]
    public void Real_id_shapes_pass(string id)
    {
        Assert.True(StripeIds.IsValid(id));
    }

    [Theory]
    [InlineData("sub_")]
    [InlineData("sub_1Qa BcD")]
    [InlineData("sub_1Qa/../x")]
    [InlineData("sub_1Qa%2F")]
    [InlineData("sub_..")]
    [InlineData("1QaBcD")]
    public async Task Ids_that_are_not_stripe_ids_are_rejected_before_a_request(string id)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Client(handler).GetSubscriptionAsync(id));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task An_over_long_id_is_rejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Client(handler).GetPaymentIntentAsync("pi_" + new string('a', 253)));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Session_lookup_takes_only_a_subscription_or_a_payment_intent()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Client(handler).FindCheckoutSessionAsync(InvoiceId));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Session_lookup_without_a_match_returns_null()
    {
        var empty = FakeStripeHandler.Routes(("/v1/checkout/sessions", SessionList()));

        Assert.Null(await Client(empty).FindCheckoutSessionAsync(PaymentIntentId));
    }

    [Fact]
    public async Task Expanded_and_unexpanded_references_both_read_as_ids()
    {
        var json = Subscription(latestInvoice: $"\"{InvoiceId}\"", items: Item().Replace($"\"product\":\"{ProductId}\"", $"\"product\":{{\"id\":\"{ProductId}\",\"object\":\"product\"}}", StringComparison.Ordinal));
        var client = Client(FakeStripeHandler.Routes(("/v1/subscriptions", json)));

        var subscription = await client.GetSubscriptionAsync(SubscriptionId);

        Assert.Equal(InvoiceId, subscription.LatestInvoice!.Id);
        Assert.Null(subscription.LatestInvoice.NextPaymentAttempt);
        Assert.Equal(ProductId, subscription.Items!.Data![0].Price!.Product);
        Assert.Equal(CustomerId, subscription.Customer);
    }

    [Fact]
    public async Task Payment_intent_reads_the_expanded_charge()
    {
        var paymentIntent = await Client(handler).GetPaymentIntentAsync(PaymentIntentId);

        Assert.Equal(ChargeId, paymentIntent.LatestCharge!.Id);
        Assert.Equal(1999, paymentIntent.LatestCharge.Amount);
        Assert.Equal(0, paymentIntent.LatestCharge.AmountRefunded);
        Assert.False(paymentIntent.LatestCharge.Disputed);
        Assert.Equal(PaymentIntentId, paymentIntent.LatestCharge.PaymentIntent);
    }

    [Fact]
    public async Task Not_found_is_not_transient_and_carries_the_stripe_code()
    {
        var client = Client(FakeStripeHandler.Always(FakeStripeHandler.Error(HttpStatusCode.NotFound, "resource_missing")));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetSubscriptionAsync(SubscriptionId));

        Assert.Equal(Store.Stripe, e.Store);
        Assert.False(e.IsTransient);
        Assert.Equal(404, e.StatusCode);
        Assert.Equal("resource_missing", e.ErrorCode);
        Assert.DoesNotContain(SubscriptionId, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_error_without_a_code_uses_the_type()
    {
        var client = Client(FakeStripeHandler.Always(FakeStripeHandler.Error(HttpStatusCode.BadRequest, null)));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetSubscriptionAsync(SubscriptionId));

        Assert.Equal("invalid_request_error", e.ErrorCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Authentication_and_permission_errors_name_the_key_but_not_its_value(HttpStatusCode status)
    {
        var client = Client(FakeStripeHandler.Always(FakeStripeHandler.Error(status, null, "invalid_request_error")));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetSubscriptionAsync(SubscriptionId));

        Assert.False(e.IsTransient);
        Assert.Contains("Check the key and its permissions", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TestKey, e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Rate_limits_and_server_errors_are_transient(HttpStatusCode status)
    {
        var client = Client(FakeStripeHandler.Always(FakeStripeHandler.Error(status, status == HttpStatusCode.TooManyRequests ? "rate_limit" : null, "api_error")));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetSubscriptionAsync(SubscriptionId));

        Assert.True(e.IsTransient);
        Assert.Equal((int)status, e.StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "true", true)]
    [InlineData(HttpStatusCode.InternalServerError, "false", false)]
    [InlineData(HttpStatusCode.BadRequest, "maybe", false)]
    public async Task Stripe_should_retry_header_overrides_the_status_rule(HttpStatusCode status, string header, bool transient)
    {
        var response = FakeStripeHandler.Error(status, "lock_timeout");
        response.Headers.Add("Stripe-Should-Retry", header);

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Client(FakeStripeHandler.Always(response)).GetSubscriptionAsync(SubscriptionId));

        Assert.Equal(transient, e.IsTransient);
    }

    [Fact]
    public async Task Retry_after_is_read_on_a_transient_error()
    {
        var response = FakeStripeHandler.Error(HttpStatusCode.TooManyRequests, "rate_limit");
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(2));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Client(FakeStripeHandler.Always(response)).GetSubscriptionAsync(SubscriptionId));

        Assert.Equal(TimeSpan.FromSeconds(2), e.RetryAfter);
    }

    [Fact]
    public async Task Client_timeout_is_transient()
    {
        var slow = new FakeStripeHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return FakeStripeHandler.Json(HttpStatusCode.OK, Subscription());
        });
        var logger = new ListLogger<StripeApiClient>();

        var e = await Assert.ThrowsAsync<StoreApiException>(() =>
            Client(slow, timeout: TimeSpan.FromMilliseconds(50), logger: logger).GetSubscriptionAsync(SubscriptionId));

        Assert.True(e.IsTransient);
        Assert.True(logger.HasEvent(2002));
    }

    [Theory]
    [InlineData(typeof(Polly.Timeout.TimeoutRejectedException))]
    [InlineData(typeof(TimeoutException))]
    public async Task Host_handler_timeout_is_transient(Type type)
    {
        var client = Client(FakeStripeHandler.Throws((Exception)Activator.CreateInstance(type, nonPublic: true)!));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetSubscriptionAsync(SubscriptionId));

        Assert.True(e.IsTransient);
        Assert.IsType(type, e.InnerException);
    }

    [Fact]
    public async Task Network_error_is_transient()
    {
        var client = Client(FakeStripeHandler.Throws(new HttpRequestException("connection refused")));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetSubscriptionAsync(SubscriptionId));

        Assert.True(e.IsTransient);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_wrapped()
    {
        using var cts = new CancellationTokenSource();
        var cancelled = new FakeStripeHandler((_, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(FakeStripeHandler.Json(HttpStatusCode.OK, Subscription()));
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(cancelled).GetSubscriptionAsync(SubscriptionId, cts.Token));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task A_body_that_is_not_an_object_is_not_transient(string body)
    {
        var client = Client(FakeStripeHandler.Always(FakeStripeHandler.Json(HttpStatusCode.OK, body)));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetSubscriptionAsync(SubscriptionId));

        Assert.False(e.IsTransient);
    }

    [Fact]
    public async Task Missing_key_is_a_configuration_error()
    {
        var options = Options();
        options.SecretKey = "";

        await Assert.ThrowsAsync<StoreConfigurationException>(() => Client(handler, options).GetSubscriptionAsync(SubscriptionId));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Log_has_the_operation_status_and_request_id_but_no_key_uri_or_body()
    {
        var response = FakeStripeHandler.Json(HttpStatusCode.OK, Subscription(metadata: Metadata(MetadataToken)));
        response.Headers.Add("Request-Id", "req_QaBcD2eFgH3iJ4");
        var logger = new ListLogger<StripeApiClient>();

        await Client(FakeStripeHandler.Always(response), logger: logger).GetSubscriptionAsync(SubscriptionId);

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(2001, entry.EventId.Id);
        Assert.Contains("GetSubscription", entry.Message, StringComparison.Ordinal);
        Assert.Contains("200", entry.Message, StringComparison.Ordinal);
        Assert.Contains("req_QaBcD2eFgH3iJ4", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TestKey, entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SubscriptionId, entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(MetadataToken, entry.Message, StringComparison.Ordinal);
    }
}
