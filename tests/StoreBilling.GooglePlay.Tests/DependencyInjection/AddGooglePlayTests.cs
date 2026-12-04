using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.GooglePlay.Api;
using StoreBilling.GooglePlay.Http;
using StoreBilling.GooglePlay.Tests.Fakes;

namespace StoreBilling.GooglePlay.Tests.DependencyInjection;

public sealed class AddGooglePlayTests
{
    private const string AccessToken = "test-oauth-token-0002";
    private static readonly string ServiceAccountJson = TestServiceAccount.Json();

    private readonly FakeHttpMessageHandler auth = FakeHttpMessageHandler.Json(
        HttpStatusCode.OK, $$"""{"access_token":"{{AccessToken}}","expires_in":3600,"token_type":"Bearer"}""");

    private static void Valid(GooglePlayOptions options)
    {
        options.PackageName = ApiHarness.PackageName;
        options.ServiceAccountJson = ServiceAccountJson;
        options.PushAudience = "https://push.example.com/google-play";
        options.PushServiceAccountEmail = "pubsub-push@example.iam.gserviceaccount.com";
    }

    private ServiceProvider Build(Action<GooglePlayOptions> configure, Action<IHttpClientBuilder>? http = null, Action<IServiceCollection>? extra = null)
    {
        var services = new ServiceCollection();
        extra?.Invoke(services);
        services.AddStoreBilling().AddGooglePlay(configure, http);
        services.AddHttpClient(GoogleHttpClientFactoryAdapter.ClientName).ConfigurePrimaryHttpMessageHandler(() => auth);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Container_builds_and_resolves_every_service()
    {
        using var provider = Build(Valid);

        provider.GetRequiredService<IStartupValidator>().Validate();
        Assert.IsType<CompositeSubscriptionVerifier>(provider.GetRequiredService<ISubscriptionVerifier>());
        Assert.IsType<GooglePlayVerifier>(Assert.Single(provider.GetServices<IStoreVerifier>()));
        Assert.IsType<GooglePlayVerifier>(provider.GetRequiredKeyedService<IStoreVerifier>(Store.GooglePlay));
        Assert.IsType<GooglePlayNotificationParser>(provider.GetRequiredService<IGooglePlayNotificationParser>());
        Assert.NotNull(provider.GetRequiredService<PushTokenVerifier>());
        Assert.NotNull(provider.GetRequiredService<GooglePlayVerifier>());
    }

    [Fact]
    public void Lifetimes_share_the_token_cache_but_not_the_client()
    {
        using var provider = Build(Valid);

        var first = provider.GetRequiredService<PlayDeveloperApiClient>();
        var second = provider.GetRequiredService<PlayDeveloperApiClient>();

        Assert.NotSame(first, second);
        Assert.Same(first.TokenProvider, second.TokenProvider);
        Assert.IsType<GoogleAccessTokenProvider>(first.TokenProvider);
        Assert.NotSame(provider.GetRequiredService<GooglePlayVerifier>(), provider.GetRequiredService<GooglePlayVerifier>());
        Assert.Same(provider.GetRequiredService<PushTokenVerifier>(), provider.GetRequiredService<PushTokenVerifier>());
    }

    [Fact]
    public void Calling_add_twice_registers_one_verifier()
    {
        var services = new ServiceCollection();
        services.AddStoreBilling().AddGooglePlay(Valid).AddGooglePlay(Valid);
        using var provider = services.BuildServiceProvider();

        Assert.Single(provider.GetServices<IStoreVerifier>());
    }

    [Fact]
    public void Http_client_has_a_30_second_timeout_that_the_host_can_change()
    {
        using var defaults = Build(Valid);
        using var changed = Build(Valid, http => http.ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(5)));

        Assert.Equal(TimeSpan.FromSeconds(30), HttpClientOf(defaults).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(5), HttpClientOf(changed).Timeout);
    }

    [Fact]
    public async Task Handler_added_to_the_auth_client_runs_for_the_token_request_and_its_timeout_is_transient()
    {
        var seen = new List<Uri>();
        using var provider = Build(
            Valid,
            extra: services => services.AddHttpClient(GoogleHttpClientFactoryAdapter.ClientName)
                .AddHttpMessageHandler(() => new RecordingTimeoutHandler(seen)));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => provider.GetRequiredService<IAccessTokenProvider>().GetAccessTokenAsync(CancellationToken.None));

        Assert.True(e.IsTransient);
        Assert.Equal(TestServiceAccount.TokenUri, Assert.Single(seen));
        Assert.Empty(auth.Requests);
    }

    private sealed class RecordingTimeoutHandler(List<Uri> seen) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            seen.Add(request.RequestUri!);
            throw new Polly.Timeout.TimeoutRejectedException();
        }
    }

    [Fact]
    public async Task Composite_dispatches_to_google_play_with_one_token_for_two_calls()
    {
        var api = FakeHttpMessageHandler.Json(HttpStatusCode.OK, """{"subscriptionState":"SUBSCRIPTION_STATE_ACTIVE","lineItems":[{"productId":"premium_monthly","expiryTime":"2026-04-01T00:00:00Z"}]}""");
        using var provider = Build(Valid, http => http.ConfigurePrimaryHttpMessageHandler(() => api));
        var proof = new PurchaseProof(Store.GooglePlay, "premium_monthly", ApiHarness.Token);

        var snapshot = await provider.GetRequiredService<ISubscriptionVerifier>().VerifySubscriptionAsync(proof);
        await provider.GetRequiredService<ISubscriptionVerifier>().VerifySubscriptionAsync(proof);

        Assert.Equal(SubscriptionStatus.Active, snapshot.Status);
        Assert.All(api.Requests, r => Assert.Equal("Bearer " + AccessToken, r.Authorization));
        Assert.Equal(2, api.Requests.Count);
        Assert.Single(auth.Requests);
    }

    [Fact]
    public async Task Resolved_verifier_has_the_typed_acknowledge_methods()
    {
        var api = FakeHttpMessageHandler.Route(request => FakeHttpMessageHandler.Response(
            HttpStatusCode.OK,
            request.Method == HttpMethod.Get
                ? """{"subscriptionState":"SUBSCRIPTION_STATE_ACTIVE","acknowledgementState":"ACKNOWLEDGEMENT_STATE_PENDING","lineItems":[{"productId":"premium_monthly"}]}"""
                : ""));
        using var provider = Build(Valid, http => http.ConfigurePrimaryHttpMessageHandler(() => api));

        await provider.GetRequiredService<GooglePlayVerifier>().AcknowledgeSubscriptionAsync(ApiHarness.Token);

        Assert.Equal(HttpMethod.Post, api.Requests[^1].Method);
    }

    [Fact]
    public async Task Logging_at_trace_never_writes_the_purchase_token_or_the_access_token()
    {
        var logs = new CapturingLoggerProvider();
        var api = FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}");
        using var provider = Build(
            Valid,
            http => http.ConfigurePrimaryHttpMessageHandler(() => api),
            services => services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs)));

        await provider.GetRequiredService<PlayDeveloperApiClient>().GetSubscriptionAsync(ApiHarness.Token);

        Assert.Contains(logs.Messages, m => m.Contains("GetSubscription returned 200", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, m => m.Contains(ApiHarness.Token, StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, m => m.Contains("tokens/", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, m => m.Contains(AccessToken, StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, m => m.Contains("PRIVATE KEY", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, m => m.Contains("assertion=", StringComparison.Ordinal));
    }

    [Fact]
    public void Pull_only_host_without_push_options_is_valid()
    {
        using var provider = Build(o =>
        {
            Valid(o);
            o.PushAudience = "";
            o.PushServiceAccountEmail = "";
        });

        provider.GetRequiredService<IStartupValidator>().Validate();
    }

    [Fact]
    public void Push_only_host_without_a_key_is_valid_when_state_is_not_resolved()
    {
        using var provider = Build(o =>
        {
            Valid(o);
            o.ServiceAccountJson = "";
            o.ResolveState = false;
        });

        provider.GetRequiredService<IStartupValidator>().Validate();
    }

    public static TheoryData<string, Action<GooglePlayOptions>> InvalidOptions => new()
    {
        { "PackageName is required", o => o.PackageName = " " },
        { "AcceptedEnvironments", o => o.AcceptedEnvironments = StoreEnvironments.None },
        { "required when ResolveState", o => o.ServiceAccountJson = "" },
        { "not a service account key", o => o.ServiceAccountJson = """{"type":"authorized_user"}""" },
        { "not a service account key", o => o.ServiceAccountJson = "not json" },
        { "set together", o => o.PushAudience = "" },
        { "set together", o => o.PushServiceAccountEmail = "" },
        { "email address", o => o.PushServiceAccountEmail = "not-an-email" },
        { "ApiBaseUrl must be an absolute https URL", o => o.ApiBaseUrl = new Uri("http://androidpublisher.googleapis.com/") },
        { "ApiBaseUrl must be an absolute https URL", o => o.ApiBaseUrl = new Uri("relative", UriKind.Relative) },
        { "PushCertificatesUrl must be an absolute https URL", o => o.PushCertificatesUrl = new Uri("http://certs.test/keys") },
    };

    [Theory]
    [MemberData(nameof(InvalidOptions))]
    public void Invalid_options_fail_start_validation(string expected, Action<GooglePlayOptions> change)
    {
        using var provider = Build(o =>
        {
            Valid(o);
            change(o);
        });

        var e = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());

        Assert.Contains(expected, e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not json", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_the_certificates_url_is_named_when_only_it_is_wrong()
    {
        using var provider = Build(o =>
        {
            Valid(o);
            o.PushCertificatesUrl = new Uri("http://certs.test/keys");
        });

        var e = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());

        Assert.DoesNotContain("ApiBaseUrl", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Arguments_are_checked()
    {
        var builder = new ServiceCollection().AddStoreBilling();

        Assert.Throws<ArgumentNullException>(() => builder.AddGooglePlay(null!));
        Assert.Throws<ArgumentNullException>(() => GooglePlayStoreBillingBuilderExtensions.AddGooglePlay(null!, Valid));
    }

    private static HttpClient HttpClientOf(ServiceProvider provider)
    {
        var client = provider.GetRequiredService<PlayDeveloperApiClient>();
        var field = typeof(PlayDeveloperApiClient).GetField("httpClient", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        return Assert.IsType<HttpClient>(field?.GetValue(client));
    }
}

internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> messages = new();

    public IReadOnlyCollection<string> Messages => messages;

    public ILogger CreateLogger(string categoryName) => new Capture(messages);

    public void Dispose()
    {
    }

    private sealed class Capture(System.Collections.Concurrent.ConcurrentQueue<string> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            sink.Enqueue(formatter(state, exception));
    }
}
