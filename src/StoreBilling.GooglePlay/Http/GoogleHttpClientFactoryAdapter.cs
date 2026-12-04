using Google.Apis.Http;

namespace StoreBilling.GooglePlay.Http;

/// <summary>
/// Gives <c>Google.Apis.Auth</c> (Google signing keys, and the OAuth token endpoint) the handler
/// pipeline of the named client <see cref="ClientName"/>, so the host can configure it and its
/// headers are redacted in logs.
/// </summary>
/// <remarks>
/// Google wraps the handler in its own <see cref="ConfigurableMessageHandler"/> and
/// <see cref="ConfigurableHttpClient"/>, which by default has a timeout of 100 seconds and its own
/// retries. <c>HttpClient.Timeout</c> from the host configuration does not reach that client. This
/// adapter therefore creates the Google client itself, with an explicit timeout and a single try.
/// It implements the Google interface instead of deriving from
/// <see cref="Google.Apis.Http.HttpClientFactory"/>, because <c>CreateHttpClient</c> there is not
/// virtual.
/// <para>
/// The time limit is applied in the handler, not with <see cref="HttpClient.Timeout"/>, and a request
/// that runs out of time fails with an <see cref="HttpRequestException"/> (inner
/// <see cref="TimeoutException"/>). The OAuth token refresh of <c>Google.Apis.Auth</c> tries again up to
/// three times after a cancellation that the caller did not ask for, but not after a request error.
/// </para>
/// </remarks>
internal sealed class GoogleHttpClientFactoryAdapter : Google.Apis.Http.IHttpClientFactory
{
    /// <summary>The name of the HTTP client for Google authentication requests.</summary>
    public const string ClientName = "StoreBilling.GooglePlay.Auth";

    /// <summary>The default time limit for one request to Google.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly System.Net.Http.IHttpMessageHandlerFactory handlerFactory;
    private readonly TimeSpan timeout;

    public GoogleHttpClientFactoryAdapter(System.Net.Http.IHttpMessageHandlerFactory handlerFactory)
        : this(handlerFactory, DefaultTimeout)
    {
    }

    internal GoogleHttpClientFactoryAdapter(System.Net.Http.IHttpMessageHandlerFactory handlerFactory, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(handlerFactory);
        this.handlerFactory = handlerFactory;
        this.timeout = timeout;
    }

    public ConfigurableHttpClient CreateHttpClient(CreateHttpClientArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);

        // The factory owns the handler; Google disposes its client after each key download.
        var inner = new NonDisposingHandler(handlerFactory.CreateHandler(ClientName), timeout);
        var messageHandler = new ConfigurableMessageHandler(inner)
        {
            ApplicationName = args.ApplicationName,
            GoogleApiClientHeader = args.GoogleApiClientHeader,
            UniverseDomain = args.UniverseDomain,
        };
        var client = new ConfigurableHttpClient(messageHandler) { Timeout = Timeout.InfiniteTimeSpan };
        foreach (var initializer in args.Initializers)
        {
            initializer.Initialize(client);
        }

        // A single try: the library does not retry; the host adds a resilience handler if it wants one.
        // With one try, Google's back-off handlers (added by the initializers) neither wait nor retry.
        messageHandler.NumTries = 1;
        return client;
    }

    /// <summary>
    /// Passes requests to a handler that it does not own, and never disposes that handler. The time
    /// limit covers the whole response, body included: the body is buffered inside the limit. A
    /// request that takes longer fails with an <see cref="HttpRequestException"/>.
    /// </summary>
    private sealed class NonDisposingHandler : System.Net.Http.HttpMessageHandler
    {
        private readonly System.Net.Http.HttpMessageInvoker invoker;
        private readonly TimeSpan timeout;

        public NonDisposingHandler(System.Net.Http.HttpMessageHandler inner, TimeSpan timeout)
        {
            invoker = new System.Net.Http.HttpMessageInvoker(inner, disposeHandler: false);
            this.timeout = timeout;
        }

        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            System.Net.Http.HttpResponseMessage? response = null;
            try
            {
                response = await invoker.SendAsync(request, limit.Token).ConfigureAwait(false);

                // The handler returns when the headers arrive. Buffer the body here, so the limit covers
                // it too. LoadIntoBufferAsync has no token on net8.0; there, disposing the response stops the read.
#if NET9_0_OR_GREATER
                await response.Content.LoadIntoBufferAsync(limit.Token).ConfigureAwait(false);
#else
                using (limit.Token.Register(static r => ((System.Net.Http.HttpResponseMessage)r!).Dispose(), response))
                {
                    await response.Content.LoadIntoBufferAsync().ConfigureAwait(false);
                }
#endif

                limit.Token.ThrowIfCancellationRequested();
                return response;
            }
            catch (Exception e) when (limit.IsCancellationRequested)
            {
                response?.Dispose();
                cancellationToken.ThrowIfCancellationRequested();
                throw new System.Net.Http.HttpRequestException("The request to Google timed out.", new TimeoutException("The request to Google timed out.", e));
            }
            catch
            {
                response?.Dispose();
                throw;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                invoker.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
