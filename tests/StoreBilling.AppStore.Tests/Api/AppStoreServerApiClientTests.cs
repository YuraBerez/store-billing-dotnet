using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using StoreBilling.AppStore.Tests.Fakes;
using StoreBilling.AppStore.Tests.TestPki;

namespace StoreBilling.AppStore.Tests.Api;

public sealed class AppStoreServerApiClientTests : IDisposable
{
    private const string TransactionInfo = """{"signedTransactionInfo":"synthetic.signed.transaction"}""";

    private const string NotificationHistory =
        """{"notificationHistory":[{"signedPayload":"synthetic.signed.payload","sendAttempts":[{"attemptDate":1748779200000,"sendAttemptResult":"SUCCESS"}]}],"hasMore":true,"paginationToken":"page-token-2"}""";

    private readonly TestApiKey key = new();

    public void Dispose() => key.Dispose();

    [Theory]
    [InlineData(StoreEnvironment.Production, "https://api.storekit.apple.com/inApps/v1/transactions/1000000000000002")]
    [InlineData(StoreEnvironment.Sandbox, "https://api.storekit-sandbox.apple.com/inApps/v1/transactions/1000000000000002")]
    public async Task GetTransactionInfo_calls_the_environment_url(StoreEnvironment environment, string expected)
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, TransactionInfo);
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        var response = await client.GetTransactionInfoAsync(environment, TestPayloads.TransactionId);

        Assert.Equal("synthetic.signed.transaction", response.SignedTransactionInfo);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(expected, request.Uri.AbsoluteUri);
    }

    [Fact]
    public async Task Base_urls_come_from_the_options_and_path_segments_are_escaped()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, TransactionInfo);
        var client = ApiHarness.Client(handler, ApiHarness.Options(key, o => o.ProductionBaseUrl = new Uri("https://example.com/proxy")));

        await client.GetTransactionInfoAsync(StoreEnvironment.Production, "a/b?c");

        Assert.Equal("https://example.com/proxy/inApps/v1/transactions/a%2Fb%3Fc", Assert.Single(handler.Requests).Uri.AbsoluteUri);
    }

    [Fact]
    public async Task GetTransactionHistory_sends_the_filters()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, """
            {"appAppleId":1234567890,"bundleId":"com.example.app","environment":"Production","hasMore":true,
             "revision":"rev-2","signedTransactions":["a.b.c","d.e.f"]}
            """);
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));
        var start = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var response = await client.GetTransactionHistoryAsync(
            StoreEnvironment.Production,
            TestPayloads.TransactionId,
            new TransactionHistoryRequest
            {
                Revision = "rev-1",
                StartDate = start,
                EndDate = start.AddDays(1),
                ProductIds = ["premium_monthly", "premium_yearly"],
                Revoked = false,
                Sort = "DESCENDING",
            });

        Assert.True(response.HasMore);
        Assert.Equal("rev-2", response.Revision);
        Assert.Equal(2, response.SignedTransactions.Count);
        Assert.Equal(1234567890, response.AppAppleId);
        Assert.Equal(
            "https://api.storekit.apple.com/inApps/v2/history/1000000000000002?revision=rev-1&startDate=1735689600000"
            + "&endDate=1735776000000&productId=premium_monthly&productId=premium_yearly&revoked=false&sort=DESCENDING",
            Assert.Single(handler.Requests).Uri.AbsoluteUri);
        Assert.DoesNotContain("a.b.c", response.ToString());
    }

    [Fact]
    public async Task GetTransactionHistory_without_filters_has_no_query()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, """{"hasMore":false,"signedTransactions":[]}""");
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        await client.GetTransactionHistoryAsync(StoreEnvironment.Sandbox, "1", new TransactionHistoryRequest { Revoked = true });
        await client.GetTransactionHistoryAsync(StoreEnvironment.Sandbox, "1");

        Assert.Equal("?revoked=true", handler.Requests[0].Uri.Query);
        Assert.Equal("", handler.Requests[1].Uri.Query);
    }

    [Fact]
    public async Task GetAllSubscriptionStatuses_reads_the_groups()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, """
            {"environment":"Sandbox","bundleId":"com.example.app","data":[{"subscriptionGroupIdentifier":"20000001",
             "lastTransactions":[{"status":1,"originalTransactionId":"1000000000000001",
             "signedTransactionInfo":"a.b.c","signedRenewalInfo":"d.e.f"}]}]}
            """);
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        var response = await client.GetAllSubscriptionStatusesAsync(StoreEnvironment.Sandbox, TestPayloads.OriginalTransactionId);

        var item = Assert.Single(Assert.Single(response.Data).LastTransactions);
        Assert.Equal(1, item.Status);
        Assert.Equal("a.b.c", item.SignedTransactionInfo);
        Assert.Equal("Sandbox", response.Environment);
        Assert.DoesNotContain("a.b.c", item.ToString());
        Assert.Equal(
            "https://api.storekit-sandbox.apple.com/inApps/v1/subscriptions/1000000000000001",
            Assert.Single(handler.Requests).Uri.AbsoluteUri);
    }

    [Fact]
    public async Task RequestTestNotification_posts()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, """{"testNotificationToken":"test-notification-1"}""");
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        var response = await client.RequestTestNotificationAsync(StoreEnvironment.Sandbox);

        Assert.Equal("test-notification-1", response.TestNotificationToken);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.storekit-sandbox.apple.com/inApps/v1/notifications/test", request.Uri.AbsoluteUri);
    }

    [Theory]
    [InlineData(StoreEnvironment.Production, "https://api.storekit.apple.com/inApps/v1/notifications/history")]
    [InlineData(StoreEnvironment.Sandbox, "https://api.storekit-sandbox.apple.com/inApps/v1/notifications/history")]
    public async Task GetNotificationHistory_posts_the_time_span_as_json(StoreEnvironment environment, string expected)
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, NotificationHistory);
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        var response = await client.GetNotificationHistoryAsync(environment, HistoryRequest());

        var item = Assert.Single(response.NotificationHistory);
        Assert.Equal("synthetic.signed.payload", item.SignedPayload);
        var attempt = Assert.Single(item.SendAttempts!);
        Assert.Equal("SUCCESS", attempt.SendAttemptResult);
        Assert.Equal(1748779200000, attempt.AttemptDate);
        Assert.True(response.HasMore);
        Assert.Equal("page-token-2", response.PaginationToken);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(expected, request.Uri.AbsoluteUri);
        Assert.Equal("application/json", request.ContentType);
        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal(1748736000000, body.RootElement.GetProperty("startDate").GetInt64());
        Assert.Equal(1748822400000, body.RootElement.GetProperty("endDate").GetInt64());
        Assert.Equal(2, body.RootElement.EnumerateObject().Count());
    }

    [Fact]
    public async Task GetNotificationHistory_sends_the_filters_and_the_page_token()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, NotificationHistory);
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));
        var request = HistoryRequest() with
        {
            NotificationType = "DID_RENEW",
            NotificationSubtype = "BILLING_RECOVERY",
            OnlyFailures = true,
            PaginationToken = "token/with space",
        };

        await client.GetNotificationHistoryAsync(StoreEnvironment.Production, request);

        var recorded = Assert.Single(handler.Requests);
        Assert.Equal("?paginationToken=token%2Fwith%20space", recorded.Uri.Query);
        using var body = JsonDocument.Parse(recorded.Body!);
        Assert.Equal("DID_RENEW", body.RootElement.GetProperty("notificationType").GetString());
        Assert.Equal("BILLING_RECOVERY", body.RootElement.GetProperty("notificationSubtype").GetString());
        Assert.True(body.RootElement.GetProperty("onlyFailures").GetBoolean());
        Assert.False(body.RootElement.TryGetProperty("transactionId", out _));
    }

    [Fact]
    public async Task GetNotificationHistory_filters_by_transaction()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, NotificationHistory);
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        await client.GetNotificationHistoryAsync(
            StoreEnvironment.Production,
            HistoryRequest() with { TransactionId = TestPayloads.TransactionId });

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body!);
        Assert.Equal(TestPayloads.TransactionId, body.RootElement.GetProperty("transactionId").GetString());
        Assert.Equal("", Assert.Single(handler.Requests).Uri.Query);
    }

    [Fact]
    public async Task GetNotificationHistory_accepts_an_empty_page()
    {
        var client = ApiHarness.Client(
            FakeHttpMessageHandler.Json(HttpStatusCode.OK, """{"notificationHistory":[],"hasMore":false}"""),
            ApiHarness.Options(key));

        var response = await client.GetNotificationHistoryAsync(StoreEnvironment.Production, HistoryRequest());

        Assert.Empty(response.NotificationHistory);
        Assert.False(response.HasMore);
        Assert.Null(response.PaginationToken);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, 4000015, false)]
    [InlineData(HttpStatusCode.Unauthorized, 4010001, false)]
    [InlineData(HttpStatusCode.NotFound, 4040002, true)]
    [InlineData(HttpStatusCode.NotFound, 4040010, false)]
    [InlineData(HttpStatusCode.TooManyRequests, 4290000, true)]
    [InlineData(HttpStatusCode.InternalServerError, 5000000, true)]
    public async Task GetNotificationHistory_maps_errors_as_the_other_endpoints(HttpStatusCode status, long errorCode, bool transient)
    {
        var client = ApiHarness.Client(FakeHttpMessageHandler.Json(status, $$"""{"errorCode":{{errorCode}}}"""), ApiHarness.Options(key));

        var e = await Assert.ThrowsAsync<StoreApiException>(
            () => client.GetNotificationHistoryAsync(StoreEnvironment.Production, HistoryRequest()));

        Assert.Equal((int)status, e.StatusCode);
        Assert.Equal(errorCode.ToString(System.Globalization.CultureInfo.InvariantCulture), e.ErrorCode);
        Assert.Equal(transient, e.IsTransient);
    }

    [Theory]
    [InlineData("""{"notificationHistory":null}""")]
    [InlineData("""{"hasMore":false}""")]
    [InlineData("""{"notificationHistory":[{"signedPayload":""}]}""")]
    [InlineData("""{"notificationHistory":[null]}""")]
    [InlineData("not json")]
    public async Task GetNotificationHistory_rejects_a_body_that_is_not_valid(string body)
    {
        var client = ApiHarness.Client(FakeHttpMessageHandler.Json(HttpStatusCode.OK, body), ApiHarness.Options(key));

        var e = await Assert.ThrowsAsync<StoreApiException>(
            () => client.GetNotificationHistoryAsync(StoreEnvironment.Production, HistoryRequest()));

        Assert.False(e.IsTransient);
    }

    [Fact]
    public async Task GetNotificationHistory_checks_the_request()
    {
        var client = ApiHarness.Client(FakeHttpMessageHandler.Json(HttpStatusCode.OK, NotificationHistory), ApiHarness.Options(key));

        await Assert.ThrowsAsync<ArgumentNullException>(() => client.GetNotificationHistoryAsync(StoreEnvironment.Production, null!));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetNotificationHistoryAsync(
            StoreEnvironment.Production,
            HistoryRequest() with { StartDate = HistoryRequest().EndDate.AddDays(1) }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetNotificationHistoryAsync(
            StoreEnvironment.Production,
            HistoryRequest() with { NotificationSubtype = "BILLING_RECOVERY" }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetNotificationHistoryAsync(
            StoreEnvironment.Production,
            HistoryRequest() with { NotificationType = "DID_RENEW", TransactionId = TestPayloads.TransactionId }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.GetNotificationHistoryAsync((StoreEnvironment)9, HistoryRequest()));
    }

    [Fact]
    public void Notification_history_response_hides_signed_payloads()
    {
        var response = new NotificationHistoryResponse
        {
            NotificationHistory = [new NotificationHistoryItem { SignedPayload = "synthetic.signed.payload" }],
        };

        Assert.DoesNotContain("synthetic.signed.payload", response.ToString());
        Assert.DoesNotContain("synthetic.signed.payload", response.NotificationHistory[0].ToString());
    }

    [Fact]
    public async Task Each_request_has_a_new_valid_es256_token()
    {
        var clock = new FakeTimeProvider(ApiHarness.Now);
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, TransactionInfo);
        var client = ApiHarness.Client(handler, ApiHarness.Options(key), clock);

        await client.GetTransactionInfoAsync(StoreEnvironment.Production, "1");
        clock.Advance(TimeSpan.FromSeconds(1));
        await client.GetTransactionInfoAsync(StoreEnvironment.Production, "1");

        var first = Bearer(handler.Requests[0].Authorization);
        var second = Bearer(handler.Requests[1].Authorization);
        Assert.NotEqual(first, second);

        var parts = first.Split('.');
        Assert.True(key.Key.VerifyData(
            Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]),
            JwsDecode(parts[2]),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        using var header = JsonDocument.Parse(JwsDecode(parts[0]));
        Assert.Equal("ES256", header.RootElement.GetProperty("alg").GetString());
        Assert.Equal(TestApiKey.KeyId, header.RootElement.GetProperty("kid").GetString());
        Assert.Equal("JWT", header.RootElement.GetProperty("typ").GetString());

        using var claims = JsonDocument.Parse(JwsDecode(parts[1]));
        var root = claims.RootElement;
        Assert.Equal(TestApiKey.IssuerId, root.GetProperty("iss").GetString());
        Assert.Equal("appstoreconnect-v1", root.GetProperty("aud").GetString());
        Assert.Equal(TestPayloads.BundleId, root.GetProperty("bid").GetString());
        Assert.Equal(ApiHarness.Now.ToUnixTimeSeconds(), root.GetProperty("iat").GetInt64());
        Assert.Equal(ApiHarness.Now.AddMinutes(5).ToUnixTimeSeconds(), root.GetProperty("exp").GetInt64());
    }

    [Fact]
    public async Task Without_credentials_a_call_throws_a_configuration_error_and_sends_nothing()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, TransactionInfo);
        var client = ApiHarness.Client(handler, ApiHarness.Options(null));

        await Assert.ThrowsAsync<StoreConfigurationException>(
            () => client.GetTransactionInfoAsync(StoreEnvironment.Production, "1"));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Partial_credentials_or_a_bad_key_fail_at_construction()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, TransactionInfo);
        using var p384 = new TestApiKey(ECCurve.NamedCurves.nistP384);

        Assert.Throws<StoreConfigurationException>(() => ApiHarness.Client(handler, ApiHarness.Options(null, o => o.KeyId = "ABCDEFGHIJ")));
        Assert.Throws<StoreConfigurationException>(() => ApiHarness.Client(handler, ApiHarness.Options(key, o => o.PrivateKeyPem = "not a key")));
        Assert.Throws<StoreConfigurationException>(() => ApiHarness.Client(handler, ApiHarness.Options(p384)));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, 4000006L, false)]
    [InlineData(HttpStatusCode.Unauthorized, null, false)]
    [InlineData(HttpStatusCode.Forbidden, null, false)]
    [InlineData(HttpStatusCode.NotFound, 4040010L, false)]
    [InlineData(HttpStatusCode.NotFound, 4040002L, true)]
    [InlineData(HttpStatusCode.NotFound, 4040004L, true)]
    [InlineData(HttpStatusCode.InternalServerError, 5000000L, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, null, true)]
    public async Task Error_responses_map_to_store_api_exceptions(HttpStatusCode status, long? errorCode, bool transient)
    {
        var handler = errorCode is null
            ? new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(status)))
            : FakeHttpMessageHandler.Json(status, $$"""{"errorCode":{{errorCode}},"errorMessage":"Synthetic error."}""");
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetTransactionInfoAsync(StoreEnvironment.Production, "1"));

        Assert.Equal(Store.AppStore, e.Store);
        Assert.Equal((int)status, e.StatusCode);
        Assert.Equal(errorCode?.ToString(System.Globalization.CultureInfo.InvariantCulture), e.ErrorCode);
        Assert.Equal(transient, e.IsTransient);
        Assert.Null(e.RetryAfter);
        Assert.DoesNotContain("Bearer", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Error_body_that_is_not_json_has_no_error_code()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.BadRequest, "<html>");
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetTransactionInfoAsync(StoreEnvironment.Production, "1"));

        Assert.Null(e.ErrorCode);
        Assert.False(e.IsTransient);
    }

    [Fact]
    public async Task Rate_limit_is_transient_with_retry_after_delta()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            var response = FakeHttpMessageHandler.Error(HttpStatusCode.TooManyRequests, 4290000);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return Task.FromResult(response);
        });
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetTransactionInfoAsync(StoreEnvironment.Production, "1"));

        Assert.True(e.IsTransient);
        Assert.Equal(429, e.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(7), e.RetryAfter);
    }

    [Fact]
    public async Task Rate_limit_with_retry_after_date_uses_the_clock()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(ApiHarness.Now.AddSeconds(30));
            return Task.FromResult(response);
        });
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetTransactionInfoAsync(StoreEnvironment.Production, "1"));

        Assert.Equal(TimeSpan.FromSeconds(30), e.RetryAfter);
    }

    [Fact]
    public async Task Network_error_is_transient_and_keeps_the_inner_exception()
    {
        var inner = new HttpRequestException("Connection refused.");
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromException<HttpResponseMessage>(inner));
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetTransactionInfoAsync(StoreEnvironment.Production, "1"));

        Assert.True(e.IsTransient);
        Assert.Null(e.StatusCode);
        Assert.Same(inner, e.InnerException);
    }

    [Fact]
    public async Task Timeout_is_transient()
    {
        var handler = new FakeHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var client = new AppStoreServerApiClient(
            new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(50) },
            Microsoft.Extensions.Options.Options.Create(ApiHarness.Options(key)),
            TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AppStoreServerApiClient>.Instance);

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetTransactionInfoAsync(StoreEnvironment.Production, "1"));

        Assert.True(e.IsTransient);
        Assert.IsAssignableFrom<OperationCanceledException>(e.InnerException);
    }

    [Theory]
    [MemberData(nameof(HostTimeouts))]
    public async Task Timeout_from_a_host_handler_is_transient(Exception thrown)
    {
        var handler = new FakeHttpMessageHandler((_, _) => throw thrown);
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetTransactionInfoAsync(StoreEnvironment.Production, "1"));

        Assert.True(e.IsTransient);
        Assert.Same(thrown, e.InnerException);
    }

    [Fact]
    public async Task Other_exception_from_a_host_handler_is_not_wrapped()
    {
        var handler = new FakeHttpMessageHandler((_, _) => throw new InvalidOperationException("synthetic"));
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetTransactionInfoAsync(StoreEnvironment.Production, "1"));
    }

    public static TheoryData<Exception> HostTimeouts => new()
    {
        new Polly.Timeout.TimeoutRejectedException(),
        new TimeoutException("synthetic"),
    };

    [Fact]
    public async Task Caller_cancellation_propagates()
    {
        using var cts = new CancellationTokenSource();
        var handler = new FakeHttpMessageHandler(async (_, ct) =>
        {
            await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetTransactionInfoAsync(StoreEnvironment.Production, "1", cts.Token));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("null")]
    public async Task Invalid_success_body_is_not_transient(string body)
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, body);
        var client = ApiHarness.Client(handler, ApiHarness.Options(key));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetTransactionInfoAsync(StoreEnvironment.Production, "1"));

        Assert.False(e.IsTransient);
        Assert.Equal(Store.AppStore, e.Store);
    }

    [Theory]
    [InlineData("""{"signedTransactionInfo":null}""")]
    [InlineData("""{"signedTransactionInfo":""}""")]
    public async Task Null_signed_transaction_is_a_malformed_response(string body)
    {
        var client = ApiHarness.Client(FakeHttpMessageHandler.Json(HttpStatusCode.OK, body), ApiHarness.Options(key));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => client.GetTransactionInfoAsync(StoreEnvironment.Production, "1"));

        Assert.False(e.IsTransient);
    }

    [Theory]
    [InlineData("""{"signedTransactions":null}""")]
    [InlineData("""{"signedTransactions":["a.b.c",null]}""")]
    public async Task Null_history_data_is_a_malformed_response(string body)
    {
        var client = ApiHarness.Client(FakeHttpMessageHandler.Json(HttpStatusCode.OK, body), ApiHarness.Options(key));

        await Assert.ThrowsAsync<StoreApiException>(() => client.GetTransactionHistoryAsync(StoreEnvironment.Production, "1"));
    }

    [Theory]
    [InlineData("""{"data":null}""")]
    [InlineData("""{"data":[null]}""")]
    [InlineData("""{"data":[{"lastTransactions":null}]}""")]
    [InlineData("""{"data":[{"lastTransactions":[null]}]}""")]
    public async Task Null_status_data_is_a_malformed_response(string body)
    {
        var client = ApiHarness.Client(FakeHttpMessageHandler.Json(HttpStatusCode.OK, body), ApiHarness.Options(key));

        await Assert.ThrowsAsync<StoreApiException>(() => client.GetAllSubscriptionStatusesAsync(StoreEnvironment.Production, "1"));
    }

    [Fact]
    public async Task Null_test_notification_token_is_a_malformed_response()
    {
        var client = ApiHarness.Client(FakeHttpMessageHandler.Json(HttpStatusCode.OK, """{"testNotificationToken":null}"""), ApiHarness.Options(key));

        await Assert.ThrowsAsync<StoreApiException>(() => client.RequestTestNotificationAsync(StoreEnvironment.Production));
    }

    [Fact]
    public void Public_constructor_owns_the_key_and_dispose_is_safe_to_repeat()
    {
        var client = ApiHarness.Client(FakeHttpMessageHandler.Json(HttpStatusCode.OK, TransactionInfo), ApiHarness.Options(key));

        client.Dispose();
        client.Dispose();

        Assert.ThrowsAny<ObjectDisposedException>(() => client.TokenGenerator.CreateToken());
    }

    [Fact]
    public async Task Arguments_are_checked()
    {
        var client = ApiHarness.Client(FakeHttpMessageHandler.Json(HttpStatusCode.OK, TransactionInfo), ApiHarness.Options(key));

        await Assert.ThrowsAsync<ArgumentException>(() => client.GetTransactionInfoAsync(StoreEnvironment.Production, " "));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetAllSubscriptionStatusesAsync(StoreEnvironment.Production, ""));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetTransactionHistoryAsync(StoreEnvironment.Production, ""));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.GetTransactionInfoAsync((StoreEnvironment)9, "1"));
    }

    [Fact]
    public void Response_records_hide_signed_values()
    {
        var response = new TransactionInfoResponse { SignedTransactionInfo = "synthetic.signed.value" };

        Assert.DoesNotContain("synthetic.signed.value", response.ToString());
    }

    private static string Bearer(string? authorization)
    {
        Assert.NotNull(authorization);
        Assert.StartsWith("Bearer ", authorization, StringComparison.Ordinal);
        return authorization["Bearer ".Length..];
    }

    private static byte[] JwsDecode(string part)
    {
        var padded = part.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - (padded.Length % 4)) % 4);
        return Convert.FromBase64String(padded);
    }

    private static NotificationHistoryRequest HistoryRequest() => new()
    {
        StartDate = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero),
        EndDate = new DateTimeOffset(2025, 6, 2, 0, 0, 0, TimeSpan.Zero),
    };
}
