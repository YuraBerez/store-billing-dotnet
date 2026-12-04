using System.Net;
using Google.Apis.Http;
using StoreBilling.GooglePlay.Http;

namespace StoreBilling.GooglePlay.Tests.Http;

public sealed class GoogleHttpClientFactoryAdapterTests
{
    [Fact]
    public void Client_has_a_single_try_and_the_time_limit_in_the_handler()
    {
        var factory = new StubHandlerFactory(new CountingHandler(HttpStatusCode.OK));
        var adapter = new GoogleHttpClientFactoryAdapter(factory);

        using var client = adapter.CreateHttpClient(new CreateHttpClientArgs());

        Assert.Equal(TimeSpan.FromSeconds(30), GoogleHttpClientFactoryAdapter.DefaultTimeout);
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
        Assert.Equal(1, client.MessageHandler.NumTries);
        Assert.Equal(GoogleHttpClientFactoryAdapter.ClientName, factory.RequestedName);
    }

    [Fact]
    public async Task Error_status_gets_one_request_even_with_a_back_off_initializer()
    {
        var handler = new CountingHandler(HttpStatusCode.ServiceUnavailable);
        var adapter = new GoogleHttpClientFactoryAdapter(new StubHandlerFactory(handler));
        var args = new CreateHttpClientArgs();
        args.Initializers.Add(new ExponentialBackOffInitializer(ExponentialBackOffPolicy.UnsuccessfulResponse503 | ExponentialBackOffPolicy.Exception, () => new BackOffHandler(new Google.Apis.Util.ExponentialBackOff())));

        using var client = adapter.CreateHttpClient(args);
        using var response = await client.GetAsync(new Uri("https://auth.test/token"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task Network_error_gets_one_request_even_with_a_back_off_initializer()
    {
        var handler = new CountingHandler(null);
        var adapter = new GoogleHttpClientFactoryAdapter(new StubHandlerFactory(handler));
        var args = new CreateHttpClientArgs();
        args.Initializers.Add(new ExponentialBackOffInitializer(ExponentialBackOffPolicy.Exception, () => new BackOffHandler(new Google.Apis.Util.ExponentialBackOff())));

        using var client = adapter.CreateHttpClient(args);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri("https://auth.test/token")));
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task Request_that_runs_out_of_time_is_a_request_error_after_one_try()
    {
        var handler = new SlowHandler();
        var adapter = new GoogleHttpClientFactoryAdapter(new StubHandlerFactory(handler), TimeSpan.FromMilliseconds(200));

        using var client = adapter.CreateHttpClient(new CreateHttpClientArgs());
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri("https://auth.test/token")));

        Assert.IsType<TimeoutException>(e.InnerException);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_a_timeout()
    {
        var adapter = new GoogleHttpClientFactoryAdapter(new StubHandlerFactory(new SlowHandler()), TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        using var client = adapter.CreateHttpClient(new CreateHttpClientArgs());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync(new Uri("https://auth.test/token"), cts.Token));
    }

    [Fact]
    public async Task Disposing_the_client_does_not_dispose_the_factory_handler()
    {
        var handler = new CountingHandler(HttpStatusCode.OK);
        var adapter = new GoogleHttpClientFactoryAdapter(new StubHandlerFactory(handler));

        adapter.CreateHttpClient(new CreateHttpClientArgs()).Dispose();
        using var client = adapter.CreateHttpClient(new CreateHttpClientArgs());
        using var response = await client.GetAsync(new Uri("https://auth.test/keys"));

        Assert.False(handler.Disposed);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public void Arguments_are_checked()
    {
        Assert.Throws<ArgumentNullException>(() => new GoogleHttpClientFactoryAdapter(null!));
        var adapter = new GoogleHttpClientFactoryAdapter(new StubHandlerFactory(new CountingHandler(HttpStatusCode.OK)));
        Assert.Throws<ArgumentNullException>(() => adapter.CreateHttpClient(null!));
    }

    private sealed class StubHandlerFactory(HttpMessageHandler handler) : System.Net.Http.IHttpMessageHandlerFactory
    {
        public string? RequestedName { get; private set; }

        public HttpMessageHandler CreateHandler(string name)
        {
            RequestedName = name;
            return handler;
        }
    }

    /// <summary>Answers with a status, or throws a network error when the status is null.</summary>
    private sealed class CountingHandler(HttpStatusCode? status) : HttpMessageHandler
    {
        public int Count { get; private set; }

        public bool Disposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
            Count++;
            return status is { } code
                ? Task.FromResult(new HttpResponseMessage(code))
                : throw new HttpRequestException("Synthetic network error.");
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class SlowHandler : HttpMessageHandler
    {
        public int Count { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Not reached.");
        }
    }
}
