using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.GooglePlay.Api;
using StoreBilling.GooglePlay.Logging;
using StoreBilling.GooglePlay.Serialization;

namespace StoreBilling.GooglePlay;

/// <summary>
/// A client for the Google Play Developer API: get a subscription (<c>purchases.subscriptionsv2.get</c>),
/// get a one-time purchase (<c>purchases.productsv2.getproductpurchasev2</c>), acknowledge both kinds,
/// and list voided purchases (<c>purchases.voidedpurchases.list</c>).
/// </summary>
/// <remarks>
/// <para>
/// Requests use an OAuth access token of the service account in
/// <see cref="GooglePlayOptions.ServiceAccountJson"/>, with the scope
/// <c>https://www.googleapis.com/auth/androidpublisher</c>. <c>Google.Apis.Auth</c> caches the token.
/// </para>
/// <para>
/// The client does not retry. Add a resilience handler to the <see cref="HttpClient"/> if you need
/// retries; <see cref="StoreApiException.IsTransient"/> tells which failures a retry can fix. A 403
/// often means that the service account has no access to the app in Play Console. A 410 means that
/// the purchase token is too old.
/// </para>
/// </remarks>
public sealed class PlayDeveloperApiClient
{
    /// <summary>The longest accepted purchase token or product ID, in characters.</summary>
    internal const int MaxIdentifierLength = 4 * 1024;

    private readonly HttpClient httpClient;
    private readonly GooglePlayOptions options;
    private readonly TimeProvider timeProvider;
    private readonly ILogger logger;

    /// <summary>
    /// Creates the client with its own access token cache. Token requests use the default HTTP stack of
    /// <c>Google.Apis.Auth</c>. When you use dependency injection, call <c>AddGooglePlay</c> instead: it
    /// shares one token cache between all clients and sends token requests through the named client
    /// <c>StoreBilling.GooglePlay.Auth</c> (30-second timeout, no retry).
    /// </summary>
    /// <param name="httpClient">The HTTP client. The client does not dispose it.</param>
    /// <param name="options">The Google Play options. The service account key is required for a call.</param>
    /// <param name="timeProvider">The clock for the call durations and <c>Retry-After</c> dates.</param>
    /// <param name="logger">The logger.</param>
    public PlayDeveloperApiClient(
        HttpClient httpClient,
        IOptions<GooglePlayOptions> options,
        TimeProvider timeProvider,
        ILogger<PlayDeveloperApiClient> logger)
        : this(httpClient, new GoogleAccessTokenProvider(options, null, logger ?? throw new ArgumentNullException(nameof(logger))), options, timeProvider, logger)
    {
    }

    internal PlayDeveloperApiClient(
        HttpClient httpClient,
        IAccessTokenProvider tokenProvider,
        IOptions<GooglePlayOptions> options,
        TimeProvider timeProvider,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(tokenProvider);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        this.httpClient = httpClient;
        TokenProvider = tokenProvider;
        this.options = options.Value;
        this.timeProvider = timeProvider;
        this.logger = logger;
    }

    internal IAccessTokenProvider TokenProvider { get; }

    /// <summary>The clock of the client. The verifier and the parser read the observed time of a snapshot from it, before the API call.</summary>
    internal TimeProvider TimeProvider => timeProvider;

    /// <summary>Gets a subscription purchase (<c>purchases.subscriptionsv2.get</c>).</summary>
    /// <param name="purchaseToken">The purchase token from the app.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The subscription purchase.</returns>
    /// <exception cref="ArgumentException">The token is empty or longer than 4 KiB.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The service account key is not set.</exception>
    public async Task<SubscriptionPurchaseV2> GetSubscriptionAsync(string purchaseToken, CancellationToken cancellationToken = default)
    {
        CheckIdentifier(purchaseToken, nameof(purchaseToken));
        var body = await SendAsync(
            "GetSubscription",
            HttpMethod.Get,
            "purchases/subscriptionsv2/tokens/" + Uri.EscapeDataString(purchaseToken),
            cancellationToken).ConfigureAwait(false);
        return Deserialize("GetSubscription", body, GooglePlayJsonContext.Default.SubscriptionPurchaseV2);
    }

    /// <summary>Gets a one-time product purchase (<c>purchases.productsv2.getproductpurchasev2</c>).</summary>
    /// <param name="purchaseToken">The purchase token from the app.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The product purchase.</returns>
    /// <exception cref="ArgumentException">The token is empty or longer than 4 KiB.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The service account key is not set.</exception>
    public async Task<ProductPurchaseV2> GetProductPurchaseAsync(string purchaseToken, CancellationToken cancellationToken = default)
    {
        CheckIdentifier(purchaseToken, nameof(purchaseToken));
        var body = await SendAsync(
            "GetProductPurchase",
            HttpMethod.Get,
            "purchases/productsv2/tokens/" + Uri.EscapeDataString(purchaseToken),
            cancellationToken).ConfigureAwait(false);
        return Deserialize("GetProductPurchase", body, GooglePlayJsonContext.Default.ProductPurchaseV2);
    }

    /// <summary>Acknowledges a subscription purchase (<c>purchases.subscriptions.acknowledge</c>).</summary>
    /// <param name="productId">The product ID of the subscription.</param>
    /// <param name="purchaseToken">The purchase token.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes when Google accepted the acknowledgement.</returns>
    /// <exception cref="ArgumentException">An argument is empty or longer than 4 KiB.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The service account key is not set.</exception>
    public async Task AcknowledgeSubscriptionAsync(string productId, string purchaseToken, CancellationToken cancellationToken = default)
    {
        CheckIdentifier(productId, nameof(productId));
        CheckIdentifier(purchaseToken, nameof(purchaseToken));
        await SendAsync(
            "AcknowledgeSubscription",
            HttpMethod.Post,
            "purchases/subscriptions/" + Uri.EscapeDataString(productId) + "/tokens/" + Uri.EscapeDataString(purchaseToken) + ":acknowledge",
            cancellationToken,
            jsonBody: true).ConfigureAwait(false);
    }

    /// <summary>Acknowledges a one-time product purchase (<c>purchases.products.acknowledge</c>).</summary>
    /// <param name="productId">The product ID.</param>
    /// <param name="purchaseToken">The purchase token.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes when Google accepted the acknowledgement.</returns>
    /// <exception cref="ArgumentException">An argument is empty or longer than 4 KiB.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The service account key is not set.</exception>
    public async Task AcknowledgeProductPurchaseAsync(string productId, string purchaseToken, CancellationToken cancellationToken = default)
    {
        CheckIdentifier(productId, nameof(productId));
        CheckIdentifier(purchaseToken, nameof(purchaseToken));
        await SendAsync(
            "AcknowledgeProductPurchase",
            HttpMethod.Post,
            "purchases/products/" + Uri.EscapeDataString(productId) + "/tokens/" + Uri.EscapeDataString(purchaseToken) + ":acknowledge",
            cancellationToken,
            jsonBody: true).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets one page of voided purchases (<c>purchases.voidedpurchases.list</c>): purchases that were
    /// canceled, refunded or charged back. Use it to find refunds that your server missed. Pass
    /// <see cref="TokenPagination.NextPageToken"/> in <see cref="VoidedPurchasesRequest.PageToken"/> while it is set.
    /// </summary>
    /// <param name="request">The time span, the filters and the page token, or <see langword="null"/> for the Google defaults (one-time purchases of the last 30 days).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>One page of voided purchases.</returns>
    /// <exception cref="ArgumentException">The start time is after the end time, or the page token is longer than 4 KiB.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="VoidedPurchasesRequest.MaxResults"/> is not positive.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The service account key is not set.</exception>
    public async Task<VoidedPurchasesListResponse> ListVoidedPurchasesAsync(VoidedPurchasesRequest? request = null, CancellationToken cancellationToken = default)
    {
        var body = await SendAsync(
            "ListVoidedPurchases",
            HttpMethod.Get,
            "purchases/voidedpurchases" + VoidedQuery(request),
            cancellationToken).ConfigureAwait(false);
        return Deserialize("ListVoidedPurchases", body, GooglePlayJsonContext.Default.VoidedPurchasesListResponse);
    }

    private static string VoidedQuery(VoidedPurchasesRequest? request)
    {
        if (request is null)
        {
            return "";
        }

        if (request.StartTime is { } from && request.EndTime is { } to && from > to)
        {
            throw new ArgumentException("The start time must not be after the end time.", nameof(request));
        }

        if (request.MaxResults is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.MaxResults, "MaxResults must be greater than zero.");
        }

        if (request.PageToken is { Length: > MaxIdentifierLength })
        {
            throw new ArgumentException("The page token is longer than 4 KiB.", nameof(request));
        }

        var query = new List<string>();
        if (request.StartTime is { } start)
        {
            query.Add("startTime=" + start.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        }

        if (request.EndTime is { } end)
        {
            query.Add("endTime=" + end.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        }

        if (request.IncludeSubscriptions)
        {
            query.Add("type=1");
        }

        if (request.IncludeQuantityBasedPartialRefund)
        {
            query.Add("includeQuantityBasedPartialRefund=true");
        }

        if (request.MaxResults is { } max)
        {
            query.Add("maxResults=" + max.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrEmpty(request.PageToken))
        {
            query.Add("token=" + Uri.EscapeDataString(request.PageToken));
        }

        return query.Count == 0 ? "" : "?" + string.Join('&', query);
    }

    private static void CheckIdentifier(string value, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(value, name);
        if (value.Length > MaxIdentifierLength)
        {
            throw new ArgumentException("The value is longer than 4 KiB.", name);
        }
    }

    private Uri BuildUri(string path) =>
        new(
            options.ApiBaseUrl.AbsoluteUri.TrimEnd('/') + "/androidpublisher/v3/applications/"
                + Uri.EscapeDataString(options.PackageName) + "/" + path,
            UriKind.Absolute);

    private async Task<byte[]> SendAsync(string endpoint, HttpMethod method, string path, CancellationToken cancellationToken, bool jsonBody = false)
    {
        var accessToken = await TokenProvider.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(method, BuildUri(path));
        if (jsonBody)
        {
            request.Content = new ByteArrayContent("{}"u8.ToArray());
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var started = timeProvider.GetTimestamp();
        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var elapsed = Elapsed(started);
            GooglePlayLog.ApiCallCompleted(logger, endpoint, status, elapsed);
            return response.IsSuccessStatusCode ? body : throw Failure(endpoint, response, status, body);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException e)
        {
            var elapsed = Elapsed(started);
            GooglePlayLog.ApiCallFailed(logger, endpoint, "timeout", elapsed);
            throw new StoreApiException(Store.GooglePlay, $"Google Play Developer API {endpoint} timed out.", isTransient: true, inner: e);
        }
        catch (Exception e) when (HostTimeout.Is(e))
        {
            var elapsed = Elapsed(started);
            GooglePlayLog.ApiCallFailed(logger, endpoint, "timeout", elapsed);
            throw new StoreApiException(Store.GooglePlay, $"Google Play Developer API {endpoint} timed out.", isTransient: true, inner: e);
        }
        catch (HttpRequestException e)
        {
            var elapsed = Elapsed(started);
            GooglePlayLog.ApiCallFailed(logger, endpoint, "network error", elapsed);
            throw new StoreApiException(Store.GooglePlay, $"Google Play Developer API {endpoint} failed with a network error.", isTransient: true, inner: e);
        }
    }

    private static T Deserialize<T>(string endpoint, byte[] body, JsonTypeInfo<T> typeInfo)
    {
        try
        {
            return (body.Length == 0 ? default : JsonSerializer.Deserialize(body, typeInfo))
                ?? throw new StoreApiException(Store.GooglePlay, $"Google Play Developer API {endpoint} returned an empty body.", isTransient: false);
        }
        catch (JsonException e)
        {
            throw new StoreApiException(Store.GooglePlay, $"Google Play Developer API {endpoint} returned a body that is not valid.", isTransient: false, inner: e);
        }
    }

    private StoreApiException Failure(string endpoint, HttpResponseMessage response, int status, byte[] body)
    {
        var errorCode = ReadErrorCode(body);
        var transient = status is 408 or 429 or >= 500;
        var retryAfter = status is 408 or 429 ? RetryAfter(response.Headers.RetryAfter) : null;
        var message = errorCode is null
            ? $"Google Play Developer API {endpoint} returned HTTP {status}."
            : $"Google Play Developer API {endpoint} returned HTTP {status} ({errorCode}).";
        return new StoreApiException(Store.GooglePlay, message, transient, status, errorCode, retryAfter);
    }

    /// <summary>Returns <c>error.errors[0].reason</c>, else <c>error.status</c>, else <see langword="null"/>.</summary>
    private static string? ReadErrorCode(byte[] body)
    {
        if (body.Length == 0)
        {
            return null;
        }

        try
        {
            var error = JsonSerializer.Deserialize(body, GooglePlayJsonContext.Default.GoogleErrorResponse)?.Error;
            var reason = error?.Errors is { Count: > 0 } errors ? errors[0]?.Reason : null;
            return string.IsNullOrEmpty(reason) ? (string.IsNullOrEmpty(error?.Status) ? null : error.Status) : reason;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private TimeSpan? RetryAfter(RetryConditionHeaderValue? header)
    {
        if (header?.Delta is { } delta)
        {
            return delta;
        }

        if (header?.Date is { } date)
        {
            var wait = date - timeProvider.GetUtcNow();
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private long Elapsed(long started) => (long)timeProvider.GetElapsedTime(started).TotalMilliseconds;
}
