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
        var inner = new NonDisposingHandler(handlerFactory.CreateHandler(ClientName));
        var messageHandler = new ConfigurableMessageHandler(inner)
        {
            ApplicationName = args.ApplicationName,
            GoogleApiClientHeader = args.GoogleApiClientHeader,
            UniverseDomain = args.UniverseDomain,
        };
        var client = new ConfigurableHttpClient(messageHandler) { Timeout = timeout };
        foreach (var initializer in args.Initializers)
        {
            initializer.Initialize(client);
        }

        // A single try: the library does not retry; the host adds a resilience handler if it wants one.
        // With one try, Google's back-off handlers (added by the initializers) neither wait nor retry.
        messageHandler.NumTries = 1;
        return client;
    }

    /// <summary>Passes requests to a handler that it does not own, and never disposes that handler.</summary>
    private sealed class NonDisposingHandler : System.Net.Http.HttpMessageHandler
    {
        private readonly System.Net.Http.HttpMessageInvoker invoker;

        public NonDisposingHandler(System.Net.Http.HttpMessageHandler inner)
        {
            invoker = new System.Net.Http.HttpMessageInvoker(inner, disposeHandler: false);
        }

        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken) =>
            invoker.SendAsync(request, cancellationToken);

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
