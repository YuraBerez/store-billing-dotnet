using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.AppStore.Api;
using StoreBilling.AppStore.Logging;
using StoreBilling.AppStore.Models;
using StoreBilling.AppStore.Serialization;

namespace StoreBilling.AppStore;

/// <summary>
/// A client for the App Store Server API: Get Transaction Info, Get Transaction History, Get All
/// Subscription Statuses, Request a Test Notification and Get Notification History.
/// </summary>
/// <remarks>
/// <para>
/// Each request gets a new ES256 token, as Apple asks. The base URLs come from
/// <see cref="AppStoreOptions.ProductionBaseUrl"/> and <see cref="AppStoreOptions.SandboxBaseUrl"/>.
/// The client does not retry. Add a resilience handler to the <see cref="HttpClient"/> if you need
/// retries; <see cref="StoreApiException.IsTransient"/> tells which failures a retry can fix.
/// </para>
/// <para>
/// The signed values in the responses are not verified. Verify them with
/// <see cref="SignedDataVerifier"/> before you use them.
/// </para>
/// </remarks>
public sealed class AppStoreServerApiClient : IDisposable
{
    private const string NotFoundRetryableAccount = "4040002";
    private const string NotFoundRetryableApp = "4040004";

    private readonly HttpClient httpClient;
    private readonly AppStoreOptions options;
    private readonly TimeProvider timeProvider;
    private readonly ILogger logger;
    private readonly bool ownsTokenGenerator;

    /// <summary>
    /// Creates the client. The client imports the private key from the options and owns it:
    /// call <see cref="Dispose"/> when you stop to use the client. When you use dependency
    /// injection, call <c>AddAppStore</c> instead: it shares one imported key between all clients
    /// and the container owns that key.
    /// </summary>
    /// <param name="httpClient">The HTTP client. The client does not dispose it.</param>
    /// <param name="options">The App Store options. The API credentials are required for a call.</param>
    /// <param name="timeProvider">The clock for the token dates.</param>
    /// <param name="logger">The logger.</param>
    /// <exception cref="StoreConfigurationException">Only some API credentials are set, or the key is not a P-256 PEM key.</exception>
    public AppStoreServerApiClient(
        HttpClient httpClient,
        IOptions<AppStoreOptions> options,
        TimeProvider timeProvider,
        ILogger<AppStoreServerApiClient> logger)
        : this(httpClient, CreateGenerator(options, timeProvider), options, timeProvider, logger)
    {
        ownsTokenGenerator = true;
    }

    internal AppStoreServerApiClient(
        HttpClient httpClient,
        AppStoreTokenGenerator tokenGenerator,
        IOptions<AppStoreOptions> options,
        TimeProvider timeProvider,
        ILogger<AppStoreServerApiClient> logger)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(tokenGenerator);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        this.httpClient = httpClient;
        TokenGenerator = tokenGenerator;
        this.options = options.Value;
        this.timeProvider = timeProvider;
        this.logger = logger;
    }

    internal AppStoreTokenGenerator TokenGenerator { get; }

    /// <summary>The clock of the client. The verifier reads the observed time of a snapshot from it, before the API call.</summary>
    internal TimeProvider TimeProvider => timeProvider;

    /// <summary>
    /// Releases the private key when this client created it (the public constructor). A client
    /// that dependency injection created does not own the key, so this call does nothing.
    /// </summary>
    public void Dispose()
    {
        if (ownsTokenGenerator)
        {
            TokenGenerator.Dispose();
        }
    }

    /// <summary>Gets one transaction (<c>GET /inApps/v1/transactions/{transactionId}</c>).</summary>
    /// <param name="environment">The environment to call.</param>
    /// <param name="transactionId">Any transaction ID.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The signed transaction.</returns>
    /// <exception cref="StoreApiException">The request failed. A 404 with error code <c>4040010</c> means the transaction was not found.</exception>
    /// <exception cref="StoreConfigurationException">The API credentials are not set.</exception>
    public Task<TransactionInfoResponse> GetTransactionInfoAsync(
        StoreEnvironment environment,
        string transactionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(transactionId);
        return SendAsync(
            "GetTransactionInfo",
            environment,
            HttpMethod.Get,
            "inApps/v1/transactions/" + Uri.EscapeDataString(transactionId),
            AppStoreJsonContext.Default.TransactionInfoResponse,
            r => !string.IsNullOrEmpty(r.SignedTransactionInfo),
            cancellationToken);
    }

    /// <summary>Gets one page of the transaction history of a customer (<c>GET /inApps/v2/history/{transactionId}</c>).</summary>
    /// <param name="environment">The environment to call.</param>
    /// <param name="transactionId">Any transaction ID of the customer.</param>
    /// <param name="request">Filters and paging, if any.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>One page of signed transactions.</returns>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The API credentials are not set.</exception>
    public Task<HistoryResponse> GetTransactionHistoryAsync(
        StoreEnvironment environment,
        string transactionId,
        TransactionHistoryRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(transactionId);
        return SendAsync(
            "GetTransactionHistory",
            environment,
            HttpMethod.Get,
            "inApps/v2/history/" + Uri.EscapeDataString(transactionId) + HistoryQuery(request),
            AppStoreJsonContext.Default.HistoryResponse,
            r => r.SignedTransactions is not null && r.SignedTransactions.All(t => !string.IsNullOrEmpty(t)),
            cancellationToken);
    }

    /// <summary>Gets the status of all subscriptions of a customer (<c>GET /inApps/v1/subscriptions/{transactionId}</c>).</summary>
    /// <param name="environment">The environment to call.</param>
    /// <param name="transactionId">Any transaction ID of the customer.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The statuses, grouped by subscription group.</returns>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The API credentials are not set.</exception>
    public Task<StatusResponse> GetAllSubscriptionStatusesAsync(
        StoreEnvironment environment,
        string transactionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(transactionId);
        return SendAsync(
            "GetAllSubscriptionStatuses",
            environment,
            HttpMethod.Get,
            "inApps/v1/subscriptions/" + Uri.EscapeDataString(transactionId),
            AppStoreJsonContext.Default.StatusResponse,
            r => r.Data is not null && r.Data.All(g => g?.LastTransactions is not null && g.LastTransactions.All(t => t is not null)),
            cancellationToken);
    }

    /// <summary>Asks Apple to send a test notification to the configured URL (<c>POST /inApps/v1/notifications/test</c>).</summary>
    /// <param name="environment">The environment to call.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The test notification token.</returns>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The API credentials are not set.</exception>
    public Task<SendTestNotificationResponse> RequestTestNotificationAsync(
        StoreEnvironment environment,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            "RequestTestNotification",
            environment,
            HttpMethod.Post,
            "inApps/v1/notifications/test",
            AppStoreJsonContext.Default.SendTestNotificationResponse,
            r => !string.IsNullOrEmpty(r.TestNotificationToken),
            cancellationToken);

    /// <summary>
    /// Gets one page of the notification history (<c>POST /inApps/v1/notifications/history</c>). Use it
    /// to find notifications that your server missed. Pass the <see cref="NotificationHistoryResponse.PaginationToken"/>
    /// in <see cref="NotificationHistoryRequest.PaginationToken"/> while <see cref="NotificationHistoryResponse.HasMore"/> is true.
    /// </summary>
    /// <param name="environment">The environment to call.</param>
    /// <param name="request">The time span, the filters and the page token.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>One page of signed notification payloads. They are not verified.</returns>
    /// <exception cref="ArgumentException">The start date is after the end date, a notification subtype has no type, or a type and a transaction ID are both set.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The API credentials are not set.</exception>
    public Task<NotificationHistoryResponse> GetNotificationHistoryAsync(
        StoreEnvironment environment,
        NotificationHistoryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateHistoryRequest(request);
        var body = JsonSerializer.SerializeToUtf8Bytes(
            new NotificationHistoryBody
            {
                StartDate = request.StartDate.ToUnixTimeMilliseconds(),
                EndDate = request.EndDate.ToUnixTimeMilliseconds(),
                NotificationType = request.NotificationType,
                NotificationSubtype = request.NotificationSubtype,
                OnlyFailures = request.OnlyFailures,
                TransactionId = request.TransactionId,
            },
            AppStoreJsonContext.Default.NotificationHistoryBody);
        var query = string.IsNullOrEmpty(request.PaginationToken)
            ? ""
            : "?paginationToken=" + Uri.EscapeDataString(request.PaginationToken);
        return SendAsync(
            "GetNotificationHistory",
            environment,
            HttpMethod.Post,
            "inApps/v1/notifications/history" + query,
            AppStoreJsonContext.Default.NotificationHistoryResponse,
            r => r.NotificationHistory is not null
                && r.NotificationHistory.All(i => i is not null && !string.IsNullOrEmpty(i.SignedPayload)),
            cancellationToken,
            body);
    }

    private static AppStoreTokenGenerator CreateGenerator(IOptions<AppStoreOptions> options, TimeProvider timeProvider) =>
        new(options, timeProvider);

    private static void ValidateHistoryRequest(NotificationHistoryRequest request)
    {
        if (request.StartDate > request.EndDate)
        {
            throw new ArgumentException("The start date must not be after the end date.", nameof(request));
        }

        if (!string.IsNullOrEmpty(request.NotificationSubtype) && string.IsNullOrEmpty(request.NotificationType))
        {
            throw new ArgumentException("A notification subtype needs a notification type.", nameof(request));
        }

        if (!string.IsNullOrEmpty(request.NotificationType) && !string.IsNullOrEmpty(request.TransactionId))
        {
            throw new ArgumentException("Set a notification type or a transaction ID, not both.", nameof(request));
        }
    }

    private static string HistoryQuery(TransactionHistoryRequest? request)
    {
        if (request is null)
        {
            return "";
        }

        var query = new List<string>();
        if (request.Revision is not null)
        {
            query.Add("revision=" + Uri.EscapeDataString(request.Revision));
        }

        if (request.StartDate is { } start)
        {
            query.Add("startDate=" + start.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        }

        if (request.EndDate is { } end)
        {
            query.Add("endDate=" + end.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        }

        foreach (var productId in request.ProductIds ?? [])
        {
            query.Add("productId=" + Uri.EscapeDataString(productId));
        }

        if (request.Revoked is { } revoked)
        {
            query.Add(revoked ? "revoked=true" : "revoked=false");
        }

        if (request.Sort is not null)
        {
            query.Add("sort=" + Uri.EscapeDataString(request.Sort));
        }

        return query.Count == 0 ? "" : "?" + string.Join('&', query);
    }

    private Uri BuildUri(StoreEnvironment environment, string path)
    {
        var baseUrl = environment switch
        {
            StoreEnvironment.Production => options.ProductionBaseUrl,
            StoreEnvironment.Sandbox => options.SandboxBaseUrl,
            _ => throw new ArgumentOutOfRangeException(nameof(environment), environment, "Unknown environment."),
        };
        return new Uri(baseUrl.AbsoluteUri.TrimEnd('/') + "/" + path, UriKind.Absolute);
    }

    private async Task<T> SendAsync<T>(
        string endpoint,
        StoreEnvironment environment,
        HttpMethod method,
        string path,
        JsonTypeInfo<T> typeInfo,
        Func<T, bool> isWellFormed,
        CancellationToken cancellationToken,
        byte[]? jsonBody = null)
    {
        var uri = BuildUri(environment, path);
        using var request = new HttpRequestMessage(method, uri);
        if (jsonBody is not null)
        {
            request.Content = new ByteArrayContent(jsonBody);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenGenerator.CreateToken());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var started = timeProvider.GetTimestamp();
        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var elapsed = Elapsed(started);
            AppStoreLog.ApiCallCompleted(logger, endpoint, environment, status, elapsed);
            if (!response.IsSuccessStatusCode)
            {
                throw Failure(endpoint, response, status, body);
            }

            return Deserialize(endpoint, body, typeInfo, isWellFormed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException e)
        {
            var elapsed = Elapsed(started);
            AppStoreLog.ApiCallFailed(logger, endpoint, environment, "timeout", elapsed);
            throw new StoreApiException(Store.AppStore, $"App Store Server API {endpoint} timed out.", isTransient: true, inner: e);
        }
        catch (Exception e) when (HostTimeout.Is(e))
        {
            var elapsed = Elapsed(started);
            AppStoreLog.ApiCallFailed(logger, endpoint, environment, "timeout", elapsed);
            throw new StoreApiException(Store.AppStore, $"App Store Server API {endpoint} timed out.", isTransient: true, inner: e);
        }
        catch (HttpRequestException e)
        {
            var elapsed = Elapsed(started);
            AppStoreLog.ApiCallFailed(logger, endpoint, environment, "network error", elapsed);
            throw new StoreApiException(Store.AppStore, $"App Store Server API {endpoint} failed with a network error.", isTransient: true, inner: e);
        }
    }

    private static T Deserialize<T>(string endpoint, byte[] body, JsonTypeInfo<T> typeInfo, Func<T, bool> isWellFormed)
    {
        try
        {
            var value = JsonSerializer.Deserialize(body, typeInfo)
                ?? throw new StoreApiException(Store.AppStore, $"App Store Server API {endpoint} returned an empty body.", isTransient: false);
            return isWellFormed(value)
                ? value
                : throw new StoreApiException(Store.AppStore, $"App Store Server API {endpoint} returned a body that is not valid.", isTransient: false);
        }
        catch (JsonException e)
        {
            throw new StoreApiException(Store.AppStore, $"App Store Server API {endpoint} returned a body that is not valid.", isTransient: false, inner: e);
        }
    }

    private StoreApiException Failure(string endpoint, HttpResponseMessage response, int status, byte[] body)
    {
        var errorCode = ReadErrorCode(body);
        var transient = status == 429
            || status >= 500
            || (status == 404 && errorCode is NotFoundRetryableAccount or NotFoundRetryableApp);
        var retryAfter = status == 429 ? RetryAfter(response.Headers.RetryAfter) : null;
        var message = errorCode is null
            ? $"App Store Server API {endpoint} returned HTTP {status}."
            : $"App Store Server API {endpoint} returned HTTP {status} (error code {errorCode}).";
        return new StoreApiException(Store.AppStore, message, transient, status, errorCode, retryAfter);
    }

    private static string? ReadErrorCode(byte[] body)
    {
        if (body.Length == 0)
        {
            return null;
        }

        try
        {
            var error = JsonSerializer.Deserialize(body, AppStoreJsonContext.Default.ErrorResponse);
            return error?.ErrorCode?.ToString(CultureInfo.InvariantCulture);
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
