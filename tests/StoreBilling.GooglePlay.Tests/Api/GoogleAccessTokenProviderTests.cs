using System.Net;
using System.Text;
using System.Text.Json;
using StoreBilling.GooglePlay.Api;
using StoreBilling.GooglePlay.Http;
using StoreBilling.GooglePlay.Tests.Fakes;

namespace StoreBilling.GooglePlay.Tests.Api;

/// <summary>Drives the real <c>Google.Apis.Auth</c> service account flow against a fake token endpoint.</summary>
public sealed class GoogleAccessTokenProviderTests
{
    private const string AccessToken = "test-oauth-token-0001";

    private static FakeHttpMessageHandler TokenEndpoint(HttpStatusCode status = HttpStatusCode.OK, string? body = null) =>
        FakeHttpMessageHandler.Route(request =>
        {
            Assert.Equal(TestServiceAccount.TokenUri, request.RequestUri);
            return FakeHttpMessageHandler.Response(status, body ?? $$"""{"access_token":"{{AccessToken}}","expires_in":3600,"token_type":"Bearer"}""");
        });

    private static GoogleAccessTokenProvider Provider(HttpMessageHandler authHandler, TimeSpan? timeout = null, ListLogger<PlayDeveloperApiClient>? logger = null)
    {
        var options = Microsoft.Extensions.Options.Options.Create(ApiHarness.Options(o => o.ServiceAccountJson = TestServiceAccount.Json()));
        var factory = new SingleHandlerFactory(authHandler);
        var adapter = timeout is { } limit ? new GoogleHttpClientFactoryAdapter(factory, limit) : new GoogleHttpClientFactoryAdapter(factory);
        return new GoogleAccessTokenProvider(options, adapter, logger ?? new ListLogger<PlayDeveloperApiClient>());
    }

    [Fact]
    public async Task Api_request_uses_the_oauth_token_from_token_uri()
    {
        var auth = TokenEndpoint();
        var api = FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}");
        var client = new PlayDeveloperApiClient(
            new HttpClient(api),
            Provider(auth),
            Microsoft.Extensions.Options.Options.Create(ApiHarness.Options()),
            TimeProvider.System,
            new ListLogger<PlayDeveloperApiClient>());

        await client.GetSubscriptionAsync(ApiHarness.Token);

        Assert.Equal("Bearer " + AccessToken, Assert.Single(api.Requests).Authorization);
        Assert.Single(auth.Requests);
    }

    [Fact]
    public async Task Token_is_cached()
    {
        var auth = TokenEndpoint();
        var provider = Provider(auth);

        Assert.Equal(AccessToken, await provider.GetAccessTokenAsync(CancellationToken.None));
        Assert.Equal(AccessToken, await provider.GetAccessTokenAsync(CancellationToken.None));

        Assert.Single(auth.Requests);
    }

    [Fact]
    public async Task Token_request_asks_for_the_androidpublisher_scope()
    {
        var auth = TokenEndpoint();

        await Provider(auth).GetAccessTokenAsync(CancellationToken.None);

        var form = Assert.Single(auth.Requests).Body!;
        var assertion = Uri.UnescapeDataString(form.Split('&').Single(p => p.StartsWith("assertion=", StringComparison.Ordinal))["assertion=".Length..]);
        var payload = assertion.Split('.')[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
        using var claims = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
        Assert.Equal(GoogleAccessTokenProvider.Scope, claims.RootElement.GetProperty("scope").GetString());
        Assert.Equal(TestServiceAccount.Email, claims.RootElement.GetProperty("iss").GetString());
    }

    [Fact]
    public async Task Invalid_grant_is_not_transient_and_has_the_error_code()
    {
        var auth = TokenEndpoint(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Synthetic error."}""");
        var logger = new ListLogger<PlayDeveloperApiClient>();

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Provider(auth, logger: logger).GetAccessTokenAsync(CancellationToken.None));

        Assert.False(e.IsTransient);
        Assert.Equal("invalid_grant", e.ErrorCode);
        Assert.Equal(400, e.StatusCode);
        Assert.DoesNotContain("PRIVATE KEY", e.Message, StringComparison.Ordinal);
        Assert.Equal(2003, Assert.Single(logger.Entries).EventId.Id);
    }

    [Fact]
    public async Task Server_error_is_transient_after_one_request()
    {
        var auth = TokenEndpoint(HttpStatusCode.InternalServerError, """{"error":"internal_failure"}""");

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Provider(auth).GetAccessTokenAsync(CancellationToken.None));

        Assert.True(e.IsTransient);
        Assert.Single(auth.Requests);
    }

    [Fact]
    public async Task Network_error_is_transient_after_one_request()
    {
        var auth = new FakeHttpMessageHandler((_, _) => throw new HttpRequestException("synthetic"));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Provider(auth).GetAccessTokenAsync(CancellationToken.None));

        Assert.True(e.IsTransient);
        Assert.Single(auth.Requests);
    }

    [Fact]
    public async Task Token_endpoint_that_does_not_answer_fails_at_the_adapter_timeout()
    {
        var auth = new FakeHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return FakeHttpMessageHandler.Response(HttpStatusCode.OK, "{}");
        });
        var started = DateTimeOffset.UtcNow;

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Provider(auth, TimeSpan.FromMilliseconds(300)).GetAccessTokenAsync(CancellationToken.None));

        Assert.True(e.IsTransient);
        Assert.Single(auth.Requests);
        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(20));
    }

    [Theory]
    [MemberData(nameof(PlayDeveloperApiClientTests.HostTimeouts), MemberType = typeof(PlayDeveloperApiClientTests))]
    public async Task Timeout_from_a_host_handler_is_transient(Exception thrown)
    {
        var auth = new FakeHttpMessageHandler((_, _) => throw thrown);

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Provider(auth).GetAccessTokenAsync(CancellationToken.None));

        Assert.True(e.IsTransient);
        Assert.Single(auth.Requests);
    }

    [Fact]
    public async Task Token_body_that_stalls_after_the_headers_is_transient_after_one_request()
    {
        var auth = new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StalledReadStream()),
        }));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Provider(auth, TimeSpan.FromMilliseconds(300)).GetAccessTokenAsync(CancellationToken.None));

        Assert.True(e.IsTransient);
        Assert.Single(auth.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Missing_key_is_a_configuration_error(string json)
    {
        var options = Microsoft.Extensions.Options.Options.Create(ApiHarness.Options(o => o.ServiceAccountJson = json));
        var provider = new GoogleAccessTokenProvider(options, null, new ListLogger<PlayDeveloperApiClient>());

        await Assert.ThrowsAsync<StoreConfigurationException>(() => provider.GetAccessTokenAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"type":"authorized_user","client_id":"x","client_secret":"y","refresh_token":"z"}""")]
    [InlineData("""{"type":"service_account","client_email":"a@example.com","private_key":"-----BEGIN """ + """PRIVATE KEY-----\nAAAA\n-----END """ + """PRIVATE KEY-----\n"}""")]
    public void Key_that_is_not_a_service_account_is_a_configuration_error_without_content(string json)
    {
        var e = Assert.Throws<StoreConfigurationException>(() => GoogleAccessTokenProvider.ReadServiceAccount(json));

        Assert.Equal("GooglePlayOptions.ServiceAccountJson is not a service account key.", e.Message);
    }

    /// <summary>A body that sends nothing until it is disposed.</summary>
    private sealed class StalledReadStream : MemoryStream
    {
        private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await closed.Task.WaitAsync(cancellationToken);
            throw new ObjectDisposedException(nameof(StalledReadStream));
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        protected override void Dispose(bool disposing)
        {
            closed.TrySetResult();
            base.Dispose(disposing);
        }
    }
}
