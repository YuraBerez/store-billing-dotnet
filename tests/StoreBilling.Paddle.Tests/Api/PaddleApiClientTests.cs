using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Time.Testing;
using StoreBilling.Paddle.Tests.Fakes;
using static StoreBilling.Paddle.Tests.Fakes.PaddleApi;

namespace StoreBilling.Paddle.Tests.Api;

public sealed class PaddleApiClientTests
{
    private readonly FakePaddleHandler handler = FakePaddleHandler.Routes(
        ("/subscriptions?", List(false, Subscription())),
        ("/subscriptions/", Data(Subscription())),
        ("/transactions?", List(false, Transaction())),
        ("/transactions/", Data(Transaction())),
        ("/adjustments", List(false, Adjustment())),
        ("/events", List(false, Event("evt_01hv8x4k2n3p5q6r7s8t9v0w1x", "subscription.activated", $$"""{"id":"{{SubscriptionId}}"}"""))));

    [Fact]
    public async Task Every_request_is_a_get_with_the_key_the_version_and_no_idempotency_key()
    {
        var client = Client(handler);

        await client.GetSubscriptionAsync(SubscriptionId);
        await client.GetTransactionAsync(TransactionId);
        await client.ListAdjustmentsAsync(TransactionId);
        await client.ListCompletedTransactionsAsync(SubscriptionId);
        await client.ListSubscriptionsAsync(new PaddleSubscriptionQuery());

        Assert.Equal(5, handler.Requests.Count);
        Assert.All(handler.Requests, r =>
        {
            Assert.Equal(HttpMethod.Get, r.Method);
            Assert.Equal("https", r.Uri.Scheme);
            Assert.Equal("sandbox-api.paddle.com", r.Uri.Host);
            Assert.Equal("Bearer " + SandboxKey, r.Headers["Authorization"]);
            Assert.Equal("1", r.Headers["Paddle-Version"]);
            Assert.Equal("application/json", r.Headers["Accept"]);
            Assert.StartsWith("StoreBilling.Paddle/", r.Headers["User-Agent"], StringComparison.Ordinal);
            Assert.False(r.Headers.ContainsKey("Idempotency-Key"));
        });
    }

    [Fact]
    public async Task Live_environment_uses_the_live_host()
    {
        await Client(handler, Options(StoreEnvironment.Production)).GetSubscriptionAsync(SubscriptionId);

        Assert.Equal("api.paddle.com", handler.Requests[0].Uri.Host);
        Assert.Equal("Bearer " + LiveKey, handler.Requests[0].Headers["Authorization"]);
    }

    [Fact]
    public async Task Base_url_option_overrides_the_host_and_version_option_is_sent()
    {
        var options = Options();
        options.ApiBaseUrl = new Uri("https://proxy.example.com/paddle/");
        options.ApiVersion = 2;
        var proxy = FakePaddleHandler.Routes(("/paddle/subscriptions/", Data(Subscription())));

        await Client(proxy, options).GetSubscriptionAsync(SubscriptionId);

        Assert.Equal("proxy.example.com", proxy.Requests[0].Uri.Host);
        Assert.Equal("2", proxy.Requests[0].Headers["Paddle-Version"]);
    }

    [Fact]
    public async Task Requests_use_the_documented_paths_and_filters()
    {
        var client = Client(handler);

        await client.GetSubscriptionAsync(SubscriptionId);
        await client.GetTransactionAsync(TransactionId);
        await client.ListCompletedTransactionsAsync(SubscriptionId, after: OtherTransactionId);
        await client.ListAdjustmentsAsync(TransactionId, AdjustmentId);
        await client.ListSubscriptionsAsync(new PaddleSubscriptionQuery { Status = "canceled", CustomerId = CustomerId }, SubscriptionId);

        Assert.Equal(
            [
                $"/subscriptions/{SubscriptionId}",
                $"/transactions/{TransactionId}",
                $"/transactions?subscription_id={SubscriptionId}&status=completed&per_page=30&order_by=id[DESC]&after={OtherTransactionId}",
                $"/adjustments?transaction_id={TransactionId}&per_page=50&after={AdjustmentId}",
                $"/subscriptions?per_page=200&order_by=id[ASC]&status=canceled&customer_id={CustomerId}&after={SubscriptionId}",
            ],
            handler.Requests.Select(r => r.Target));
        Assert.False(handler.Requests[0].Headers.ContainsKey("Skip-Count"));
        Assert.Equal("true", handler.Requests[2].Headers["Skip-Count"]);
    }

    [Fact]
    public async Task Events_are_listed_oldest_first_from_a_time_with_types()
    {
        var page = await Client(handler).ListEventsAsync(
            new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.FromHours(2)),
            ["subscription.activated", "transaction.completed"],
            "evt_01hv8x4k2n3p5q6r7s8t9v0w0a");

        Assert.Equal(
            "/events?per_page=200&order_by=id[ASC]&from=2026-12-01T06:30:00Z&event_type=subscription.activated,transaction.completed&after=evt_01hv8x4k2n3p5q6r7s8t9v0w0a",
            handler.Requests[0].Target);
        var paddleEvent = Assert.Single(page.Data!);
        Assert.Equal("subscription.activated", paddleEvent.EventType);
        Assert.Equal(SubscriptionId, paddleEvent.Data.Id);
        Assert.False(page.HasMore);
    }

    // An event ID is a ULID: 01m907y580 is 2026-12-04T10:00:00Z in milliseconds. The client reads the time from the ID.
    private const string UlidEvent = "evt_01m907y5800000000000000000";
    private const string LaterEvent = "evt_01m907y5810000000000000000";
    private const string EarlierEvent = "evt_01m907y57z0000000000000000";

    [Theory]
    [InlineData("evt_01m907y5800000000000000000", "2026-12-04T10:00:00Z")]
    [InlineData("evt_01M907Y5800000000000000000", "2026-12-04T10:00:00Z")]
    [InlineData("evt_00000000010000000000000000", "1970-01-01T00:00:00.001Z")]
    public void Ulid_time_is_read_from_the_id(string id, string expected)
    {
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), PaddleApiClient.UlidTime(id));
    }

    [Theory]
    [InlineData("evt_01m907y580")]
    [InlineData("evt_01u907y5800000000000000000")] // 'u' is not in the alphabet
    [InlineData("evt_81m907y5800000000000000000")] // beyond 48 bits
    [InlineData("evt_00000000000000000000000000")] // time zero
    [InlineData("nounderscore")]
    public void Not_a_ulid_has_no_time(string id)
    {
        Assert.Null(PaddleApiClient.UlidTime(id));
    }

    [Fact]
    public async Task Find_event_lists_from_five_minutes_before_the_id_time_oldest_first_and_keeps_the_exact_match()
    {
        var routes = FakePaddleHandler.Routes(("/events", List(
            false,
            Event(EarlierEvent, "transaction.created", $$"""{"id":"{{TransactionId}}"}"""),
            Event(UlidEvent, "subscription.activated", $$"""{"id":"{{SubscriptionId}}"}"""),
            Event(LaterEvent, "transaction.created", $$"""{"id":"{{TransactionId}}"}"""))));

        var found = await Client(routes).FindEventAsync(UlidEvent);

        Assert.Equal("subscription.activated", found!.EventType);
        Assert.Equal("/events?per_page=200&order_by=id[ASC]&from=2026-12-04T09:55:00Z", routes.Requests[0].Target);
    }

    [Fact]
    public async Task Find_event_pages_by_the_last_id_until_the_match()
    {
        var handler = new FakePaddleHandler((request, _) =>
        {
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            var json = query.Contains("after=" + EarlierEvent, StringComparison.Ordinal)
                ? List(false, Event(UlidEvent, "subscription.activated", $$"""{"id":"{{SubscriptionId}}"}"""))
                : List(true, Event(EarlierEvent, "transaction.created", $$"""{"id":"{{TransactionId}}"}"""));
            return Task.FromResult(FakePaddleHandler.Json(HttpStatusCode.OK, json));
        });

        var found = await Client(handler).FindEventAsync(UlidEvent);

        Assert.Equal(UlidEvent, found!.EventId);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Find_event_stops_at_a_later_id_and_returns_null()
    {
        var handler = FakePaddleHandler.Routes(("/events", List(true, Event(LaterEvent, "transaction.created", $$"""{"id":"{{TransactionId}}"}"""))));

        Assert.Null(await Client(handler).FindEventAsync(UlidEvent));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Find_event_returns_null_for_an_empty_stream_or_when_no_more_pages()
    {
        Assert.Null(await Client(FakePaddleHandler.Routes(("/events", List(true)))).FindEventAsync(UlidEvent));
        Assert.Null(await Client(FakePaddleHandler.Routes(("/events", List(false, Event(EarlierEvent, "a.b", "{}"))))).FindEventAsync(UlidEvent));
    }

    [Fact]
    public async Task Find_event_for_an_id_without_a_time_searches_from_ninety_days_back()
    {
        var handler = FakePaddleHandler.Routes(("/events", List(false)));

        Assert.Null(await Client(handler).FindEventAsync("evt_01hv8x4k2n"));

        Assert.Contains("from=2026-09-05T09:55:00Z", handler.Requests[0].Target, StringComparison.Ordinal); // 2026-12-04T10:00Z minus 90 days and 5 minutes
    }

    [Fact]
    public async Task Event_with_a_bad_envelope_is_an_error()
    {
        var bad = FakePaddleHandler.Routes(("/events", """{"data":[{"event_id":"bad id","event_type":"a.b","occurred_at":"2026-12-04T10:00:00Z","data":{}}]}"""));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Client(bad).ListEventsAsync(Start));

        Assert.False(e.IsTransient);
    }

    [Theory]
    [InlineData("")]
    [InlineData("sub_")]
    [InlineData("sub 1")]
    [InlineData("sub_1/../x")]
    [InlineData("sub_1%2F")]
    [InlineData("SUB_01hv")]
    public async Task Bad_ids_are_rejected_before_any_request(string id)
    {
        var client = Client(handler);

        await Assert.ThrowsAsync<ArgumentException>(() => client.GetSubscriptionAsync(id));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetTransactionAsync(id));
        await Assert.ThrowsAsync<ArgumentException>(() => client.ListAdjustmentsAsync(id));
        await Assert.ThrowsAsync<ArgumentException>(() => client.ListCompletedTransactionsAsync(SubscriptionId, id));
        await Assert.ThrowsAsync<ArgumentException>(() => client.FindEventAsync(id));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Bad_filters_are_rejected_before_any_request()
    {
        var client = Client(handler);

        await Assert.ThrowsAsync<ArgumentException>(() => client.ListSubscriptionsAsync(new PaddleSubscriptionQuery { Status = "all" }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.ListSubscriptionsAsync(new PaddleSubscriptionQuery { CustomerId = "x y" }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.ListEventsAsync(Start, ["Bad Type"]));
        await Assert.ThrowsAsync<ArgumentException>(() => client.ListEventsAsync(Start, Enumerable.Range(0, 51).Select(i => "a.b").ToArray()));
        await Assert.ThrowsAsync<ArgumentNullException>(() => client.ListSubscriptionsAsync(null!));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Missing_key_is_a_configuration_error()
    {
        var options = Options();
        options.ApiKey = "";

        await Assert.ThrowsAsync<StoreConfigurationException>(() => Client(handler, options).GetSubscriptionAsync(SubscriptionId));
    }

    [Fact]
    public async Task Models_are_tolerant_of_unknown_fields_and_read_the_known_ones()
    {
        var subscription = await Client(handler).GetSubscriptionAsync(SubscriptionId);

        Assert.Equal(SubscriptionId, subscription.Id);
        Assert.Equal("active", subscription.Status);
        Assert.Equal(Start, subscription.StartedAt);
        Assert.Equal(PeriodEnd, subscription.CurrentBillingPeriod!.EndsAt);
        Assert.Equal(PriceId, subscription.Items![0].Price!.Id);
        Assert.Equal("1999", subscription.Items[0].Price!.UnitPrice!.Amount);
        Assert.Equal(Token, PaddleMapper.CustomDataValue(subscription.CustomData, "account_token"));
        Assert.Null(PaddleMapper.CustomDataValue(subscription.CustomData, "other")); // a number is not a token
    }

    // Errors

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "not_found", false)]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_failed", false)]
    [InlineData(HttpStatusCode.Forbidden, "forbidden", false)]
    [InlineData(HttpStatusCode.BadRequest, "invalid_field", false)]
    [InlineData(HttpStatusCode.TooManyRequests, "too_many_requests", true)]
    [InlineData(HttpStatusCode.InternalServerError, "internal_error", true)]
    [InlineData(HttpStatusCode.BadGateway, null, true)]
    [InlineData(HttpStatusCode.RequestTimeout, null, true)]
    public async Task Http_errors_map_to_store_api_exceptions(HttpStatusCode status, string? code, bool transient)
    {
        var failing = FakePaddleHandler.Always(FakePaddleHandler.Error(status, code));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Client(failing).GetSubscriptionAsync(SubscriptionId));

        Assert.Equal(Store.Paddle, e.Store);
        Assert.Equal((int)status, e.StatusCode);
        Assert.Equal(transient, e.IsTransient);
        Assert.Equal(code ?? "request_error", e.ErrorCode);
        // The detail repeats a request value; it is never copied into the message.
        Assert.DoesNotContain(SubscriptionId, e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SandboxKey, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Auth_errors_point_at_the_key_and_the_environment()
    {
        var failing = FakePaddleHandler.Always(FakePaddleHandler.Error(HttpStatusCode.Forbidden, "forbidden"));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Client(failing).GetSubscriptionAsync(SubscriptionId));

        Assert.Contains("Environment", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retry_after_seconds_is_read_on_a_429_only()
    {
        var response = FakePaddleHandler.Error(HttpStatusCode.TooManyRequests, "too_many_requests");
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Client(FakePaddleHandler.Always(response)).GetSubscriptionAsync(SubscriptionId));
        Assert.Equal(TimeSpan.FromSeconds(60), e.RetryAfter);

        var notFound = FakePaddleHandler.Error(HttpStatusCode.NotFound, "not_found");
        notFound.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
        var other = await Assert.ThrowsAsync<StoreApiException>(() => Client(FakePaddleHandler.Always(notFound)).GetSubscriptionAsync(SubscriptionId));
        Assert.Null(other.RetryAfter);
    }

    [Fact]
    public async Task Retry_after_date_is_relative_to_the_clock()
    {
        var clock = new FakeTimeProvider(PaddleWebhook.Now);
        var response = FakePaddleHandler.Error(HttpStatusCode.TooManyRequests, "too_many_requests");
        response.Headers.RetryAfter = new RetryConditionHeaderValue(PaddleWebhook.Now.AddSeconds(45));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Client(FakePaddleHandler.Always(response), timeProvider: clock).GetSubscriptionAsync(SubscriptionId));

        Assert.Equal(TimeSpan.FromSeconds(45), e.RetryAfter);
    }

    [Fact]
    public async Task Network_error_is_transient()
    {
        var failing = FakePaddleHandler.Throws(new HttpRequestException("connection refused"));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Client(failing).GetSubscriptionAsync(SubscriptionId));

        Assert.True(e.IsTransient);
        Assert.IsType<HttpRequestException>(e.InnerException);
    }

    [Fact]
    public async Task Http_client_timeout_is_transient()
    {
        var slow = new FakePaddleHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage();
        });

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Client(slow, timeout: TimeSpan.FromMilliseconds(50)).GetSubscriptionAsync(SubscriptionId));

        Assert.True(e.IsTransient);
    }

    [Fact]
    public async Task Timeout_from_a_host_handler_is_transient()
    {
        var failing = FakePaddleHandler.Throws(new Polly.Timeout.TimeoutRejectedException());

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Client(failing).GetSubscriptionAsync(SubscriptionId));

        Assert.True(e.IsTransient);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_wrapped()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var honoring = new FakePaddleHandler((_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(FakePaddleHandler.Json(HttpStatusCode.OK, Data(Subscription())));
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(honoring).GetSubscriptionAsync(SubscriptionId, cts.Token));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{not json")]
    [InlineData("""{"data":null}""")]
    [InlineData("""{"data":{"id":5}}""")]
    public async Task Unusable_success_body_is_a_non_transient_error(string body)
    {
        var bad = FakePaddleHandler.Always(FakePaddleHandler.Json(HttpStatusCode.OK, body));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Client(bad).GetSubscriptionAsync(SubscriptionId));

        Assert.False(e.IsTransient);
    }

    [Fact]
    public async Task Logs_the_operation_status_and_request_id_but_no_key_or_id()
    {
        var log = new ListLogger<PaddleApiClient>();
        var failing = FakePaddleHandler.Always(FakePaddleHandler.Error(HttpStatusCode.NotFound, "not_found"));

        await Assert.ThrowsAsync<StoreApiException>(() => Client(failing, logger: log).GetSubscriptionAsync(SubscriptionId));

        var entry = Assert.Single(log.Entries);
        Assert.Equal(2001, entry.EventId.Id);
        Assert.Contains("GetSubscription", entry.Message, StringComparison.Ordinal);
        Assert.Contains("404", entry.Message, StringComparison.Ordinal);
        Assert.Contains("req-0001", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SandboxKey, entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SubscriptionId, entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Null_arguments_throw()
    {
        Assert.Throws<ArgumentNullException>(() => new PaddleApiClient(null!, Microsoft.Extensions.Options.Options.Create(Options()), TimeProvider.System, new ListLogger<PaddleApiClient>()));
    }
}
