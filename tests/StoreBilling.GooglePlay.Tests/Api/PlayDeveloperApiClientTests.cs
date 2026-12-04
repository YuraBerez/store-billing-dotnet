using System.Net;
using StoreBilling.GooglePlay.Tests.Fakes;
using StoreBilling.GooglePlay.Tests.Models;

namespace StoreBilling.GooglePlay.Tests.Api;

public sealed class PlayDeveloperApiClientTests
{
    [Fact]
    public async Task Get_subscription_calls_subscriptionsv2_with_the_access_token()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, RawModelSamples.Subscription);

        var subscription = await ApiHarness.Client(handler).GetSubscriptionAsync(ApiHarness.Token);

        Assert.Equal("SUBSCRIPTION_STATE_ACTIVE", subscription.SubscriptionState);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(ApiHarness.ApiRoot + "purchases/subscriptionsv2/tokens/test-token-0001", request.Uri.AbsoluteUri);
        Assert.Equal("Bearer " + FakeAccessTokenProvider.Token, request.Authorization);
    }

    [Fact]
    public async Task Get_product_purchase_calls_productsv2()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, RawModelSamples.ProductPurchase);

        var purchase = await ApiHarness.Client(handler).GetProductPurchaseAsync(ApiHarness.Token);

        Assert.Equal("GPA.0000-0000-0000-00002", purchase.OrderId);
        Assert.Equal(ApiHarness.ApiRoot + "purchases/productsv2/tokens/test-token-0001", Assert.Single(handler.Requests).Uri.AbsoluteUri);
    }

    [Fact]
    public async Task Acknowledge_subscription_posts_an_empty_json_object()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.NoContent, "");

        await ApiHarness.Client(handler).AcknowledgeSubscriptionAsync("premium_monthly", ApiHarness.Token);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(ApiHarness.ApiRoot + "purchases/subscriptions/premium_monthly/tokens/test-token-0001:acknowledge", request.Uri.AbsoluteUri);
        Assert.Equal("{}", request.Body);
        Assert.Equal("application/json", request.ContentType);
    }

    [Fact]
    public async Task Acknowledge_product_purchase_accepts_a_body()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}");

        await ApiHarness.Client(handler).AcknowledgeProductPurchaseAsync("lifetime_unlock", ApiHarness.Token);

        Assert.Equal(ApiHarness.ApiRoot + "purchases/products/lifetime_unlock/tokens/test-token-0001:acknowledge", Assert.Single(handler.Requests).Uri.AbsoluteUri);
    }

    [Fact]
    public async Task Path_segments_are_escaped()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}");

        await ApiHarness.Client(handler).AcknowledgeSubscriptionAsync("a/b", "x/y+z=");

        Assert.EndsWith("purchases/subscriptions/a%2Fb/tokens/x%2Fy%2Bz%3D:acknowledge", Assert.Single(handler.Requests).Uri.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Base_url_and_package_name_come_from_the_options()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}");
        var options = ApiHarness.Options(o =>
        {
            o.ApiBaseUrl = new Uri("https://play.test/base/");
            o.PackageName = "com.example.other";
        });

        await ApiHarness.Client(handler, options).GetSubscriptionAsync(ApiHarness.Token);

        Assert.Equal("https://play.test/base/androidpublisher/v3/applications/com.example.other/purchases/subscriptionsv2/tokens/test-token-0001", Assert.Single(handler.Requests).Uri.AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public async Task Empty_token_is_rejected_before_a_request(string? token)
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}");

        await Assert.ThrowsAnyAsync<ArgumentException>(() => ApiHarness.Client(handler).GetSubscriptionAsync(token!));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Token_longer_than_4_KiB_is_rejected()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}");

        await Assert.ThrowsAsync<ArgumentException>(() => ApiHarness.Client(handler).GetProductPurchaseAsync(new string('a', 4097)));
        await Assert.ThrowsAsync<ArgumentException>(() => ApiHarness.Client(handler).AcknowledgeProductPurchaseAsync(new string('a', 4097), ApiHarness.Token));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task Client_errors_are_not_transient_and_keep_the_reason(HttpStatusCode status)
    {
        var handler = FakeHttpMessageHandler.Route(_ => FakeHttpMessageHandler.Error(status, "purchaseTokenNoLongerValid"));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => ApiHarness.Client(handler).GetSubscriptionAsync(ApiHarness.Token));

        Assert.False(e.IsTransient);
        Assert.Equal((int)status, e.StatusCode);
        Assert.Equal("purchaseTokenNoLongerValid", e.ErrorCode);
        Assert.Equal(Store.GooglePlay, e.Store);
        Assert.DoesNotContain(ApiHarness.Token, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Error_code_falls_back_to_the_status_without_errors()
    {
        var handler = FakeHttpMessageHandler.Route(_ => FakeHttpMessageHandler.Error(HttpStatusCode.NotFound, reason: null, googleStatus: "NOT_FOUND"));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => ApiHarness.Client(handler).GetSubscriptionAsync(ApiHarness.Token));

        Assert.Equal("NOT_FOUND", e.ErrorCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"error":{}}""")]
    public async Task Error_without_a_readable_body_has_no_error_code(string body)
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.BadRequest, body);

        var e = await Assert.ThrowsAsync<StoreApiException>(() => ApiHarness.Client(handler).GetSubscriptionAsync(ApiHarness.Token));

        Assert.Null(e.ErrorCode);
        Assert.Equal(400, e.StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Throttling_is_transient_with_retry_after(HttpStatusCode status)
    {
        var handler = FakeHttpMessageHandler.Route(_ =>
        {
            var response = FakeHttpMessageHandler.Error(status);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return response;
        });

        var e = await Assert.ThrowsAsync<StoreApiException>(() => ApiHarness.Client(handler).GetSubscriptionAsync(ApiHarness.Token));

        Assert.True(e.IsTransient);
        Assert.Equal(TimeSpan.FromSeconds(7), e.RetryAfter);
    }

    [Fact]
    public async Task Retry_after_date_is_relative_to_the_time_provider()
    {
        var handler = FakeHttpMessageHandler.Route(_ =>
        {
            var response = FakeHttpMessageHandler.Error(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(ApiHarness.Now.AddSeconds(30));
            return response;
        });

        var e = await Assert.ThrowsAsync<StoreApiException>(() => ApiHarness.Client(handler).GetSubscriptionAsync(ApiHarness.Token));

        Assert.Equal(TimeSpan.FromSeconds(30), e.RetryAfter);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Server_errors_are_transient(HttpStatusCode status)
    {
        var handler = FakeHttpMessageHandler.Route(_ => FakeHttpMessageHandler.Error(status));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => ApiHarness.Client(handler).AcknowledgeSubscriptionAsync("premium_monthly", ApiHarness.Token));

        Assert.True(e.IsTransient);
        Assert.Null(e.RetryAfter);
    }

    [Fact]
    public async Task Network_error_is_transient_with_the_inner_exception()
    {
        var handler = new FakeHttpMessageHandler((_, _) => throw new HttpRequestException("synthetic"));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => ApiHarness.Client(handler).GetSubscriptionAsync(ApiHarness.Token));

        Assert.True(e.IsTransient);
        Assert.IsType<HttpRequestException>(e.InnerException);
    }

    [Fact]
    public async Task Timeout_is_transient()
    {
        var handler = new FakeHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return FakeHttpMessageHandler.Response(HttpStatusCode.OK, "{}");
        });

        var e = await Assert.ThrowsAsync<StoreApiException>(() => ApiHarness.Client(handler, timeout: TimeSpan.FromMilliseconds(100)).GetSubscriptionAsync(ApiHarness.Token));

        Assert.True(e.IsTransient);
    }

    [Theory]
    [MemberData(nameof(HostTimeouts))]
    public async Task Timeout_from_a_host_handler_is_transient(Exception thrown)
    {
        var handler = new FakeHttpMessageHandler((_, _) => throw thrown);

        var e = await Assert.ThrowsAsync<StoreApiException>(() => ApiHarness.Client(handler).GetSubscriptionAsync(ApiHarness.Token));

        Assert.True(e.IsTransient);
        Assert.Same(thrown, e.InnerException);
    }

    [Fact]
    public async Task Other_exception_from_a_host_handler_is_not_wrapped()
    {
        var handler = new FakeHttpMessageHandler((_, _) => throw new InvalidOperationException("synthetic"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => ApiHarness.Client(handler).GetSubscriptionAsync(ApiHarness.Token));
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
            return FakeHttpMessageHandler.Response(HttpStatusCode.OK, "{}");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ApiHarness.Client(handler).GetSubscriptionAsync(ApiHarness.Token, cts.Token));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("not json")]
    [InlineData("[]")]
    public async Task Invalid_success_body_is_not_transient(string body)
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, body);

        var e = await Assert.ThrowsAsync<StoreApiException>(() => ApiHarness.Client(handler).GetProductPurchaseAsync(ApiHarness.Token));

        Assert.False(e.IsTransient);
        Assert.Equal(Store.GooglePlay, e.Store);
    }

    [Fact]
    public async Task Missing_credentials_fail_before_a_request()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}");
        var tokens = new FakeAccessTokenProvider { Failure = new StoreConfigurationException("synthetic") };

        await Assert.ThrowsAsync<StoreConfigurationException>(() => ApiHarness.Client(handler, tokenProvider: tokens).GetSubscriptionAsync(ApiHarness.Token));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Public_constructor_without_a_service_account_key_throws_a_configuration_error()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}");
        var client = new PlayDeveloperApiClient(
            new HttpClient(handler),
            Microsoft.Extensions.Options.Options.Create(ApiHarness.Options()),
            TimeProvider.System,
            new ListLogger<PlayDeveloperApiClient>());

        await Assert.ThrowsAsync<StoreConfigurationException>(() => client.GetSubscriptionAsync(ApiHarness.Token));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Logs_have_the_endpoint_and_status_but_no_token()
    {
        var logger = new ListLogger<PlayDeveloperApiClient>();
        var handler = FakeHttpMessageHandler.Route(_ => FakeHttpMessageHandler.Error(HttpStatusCode.Gone));

        await Assert.ThrowsAsync<StoreApiException>(() => ApiHarness.Client(handler, logger: logger).GetSubscriptionAsync(ApiHarness.Token));

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(2001, entry.EventId.Id);
        Assert.Contains("GetSubscription", entry.Message, StringComparison.Ordinal);
        Assert.Contains("410", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ApiHarness.Token, entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeAccessTokenProvider.Token, entry.Message, StringComparison.Ordinal);
    }
}
