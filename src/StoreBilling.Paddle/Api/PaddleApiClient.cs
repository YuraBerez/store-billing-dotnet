using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.Paddle.Api;
using StoreBilling.Paddle.Logging;
using StoreBilling.Paddle.Serialization;

namespace StoreBilling.Paddle;

/// <summary>
/// A small client for the Paddle Billing API. It sends only GET requests. A read-only API key is enough
/// (permissions <c>subscription.read</c>, <c>transaction.read</c>, <c>adjustment.read</c> and <c>notification.read</c>).
/// </summary>
/// <remarks>
/// The host follows <see cref="PaddleOptions.Environment"/> (<c>api.paddle.com</c> or <c>sandbox-api.paddle.com</c>);
/// a key works on its own host only. A failure is a <see cref="StoreApiException"/>. The client does not retry:
/// add a resilience handler through the <c>configureHttpClient</c> argument of <c>AddPaddle</c> (a retry on a
/// 429 must wait for <see cref="StoreApiException.RetryAfter"/>; Paddle blocks the IP address for 60 seconds).
/// </remarks>
public sealed class PaddleApiClient
{
    private const int MaxEventTypes = 50;

    private static readonly ProductInfoHeaderValue userAgent = new(
        "StoreBilling.Paddle",
        typeof(PaddleApiClient).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");

    private static readonly HashSet<string> subscriptionStatuses = new(StringComparer.Ordinal)
    {
        "active", "canceled", "past_due", "paused", "trialing",
    };

    private readonly HttpClient httpClient;
    private readonly PaddleOptions options;
    private readonly TimeProvider timeProvider;
    private readonly ILogger logger;

    /// <summary>Creates the client. Use <c>AddPaddle</c> in the host.</summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="options">The Paddle options.</param>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="logger">The logger.</param>
    public PaddleApiClient(HttpClient httpClient, IOptions<PaddleOptions> options, TimeProvider timeProvider, ILogger<PaddleApiClient> logger)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        this.httpClient = httpClient;
        this.options = options.Value;
        this.timeProvider = timeProvider;
        this.logger = logger;
    }

    internal TimeProvider TimeProvider => timeProvider;

    /// <summary>Reads a subscription (<c>GET /subscriptions/{id}</c>).</summary>
    /// <param name="subscriptionId">The subscription ID (<c>sub_…</c>).</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async Task<PaddleSubscription> GetSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken = default) =>
        await DataAsync(
            "GetSubscription",
            "subscriptions/" + Id(subscriptionId, nameof(subscriptionId)),
            PaddleJsonContext.Default.PaddleDataEnvelopePaddleSubscription,
            cancellationToken).ConfigureAwait(false);

    /// <summary>Reads a transaction (<c>GET /transactions/{id}</c>).</summary>
    /// <param name="transactionId">The transaction ID (<c>txn_…</c>).</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async Task<PaddleTransaction> GetTransactionAsync(string transactionId, CancellationToken cancellationToken = default) =>
        await DataAsync(
            "GetTransaction",
            "transactions/" + Id(transactionId, nameof(transactionId)),
            PaddleJsonContext.Default.PaddleDataEnvelopePaddleTransaction,
            cancellationToken).ConfigureAwait(false);

    /// <summary>Lists the completed transactions of a subscription, newest first.</summary>
    /// <param name="subscriptionId">The subscription ID (<c>sub_…</c>).</param>
    /// <param name="after">The ID of the last transaction of the previous page, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public Task<PaddleList<PaddleTransaction>> ListCompletedTransactionsAsync(
        string subscriptionId,
        string? after = null,
        CancellationToken cancellationToken = default) =>
        GetAsync(
            "ListTransactions",
            "transactions?subscription_id=" + Id(subscriptionId, nameof(subscriptionId)) + "&status=completed&per_page=30&order_by=" + Uri.EscapeDataString("id[DESC]") + After(after),
            PaddleJsonContext.Default.PaddleListPaddleTransaction,
            cancellationToken);

    /// <summary>Lists the adjustments of a transaction.</summary>
    /// <param name="transactionId">The transaction ID (<c>txn_…</c>).</param>
    /// <param name="after">The ID of the last adjustment of the previous page, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public Task<PaddleList<PaddleAdjustment>> ListAdjustmentsAsync(
        string transactionId,
        string? after = null,
        CancellationToken cancellationToken = default) =>
        GetAsync(
            "ListAdjustments",
            "adjustments?transaction_id=" + Id(transactionId, nameof(transactionId)) + "&per_page=50" + After(after),
            PaddleJsonContext.Default.PaddleListPaddleAdjustment,
            cancellationToken);

    /// <summary>Lists subscriptions.</summary>
    /// <param name="query">The filters.</param>
    /// <param name="after">The ID of the last subscription of the previous page, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public Task<PaddleList<PaddleSubscription>> ListSubscriptionsAsync(
        PaddleSubscriptionQuery query,
        string? after = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var path = new StringBuilder("subscriptions?per_page=200&order_by=").Append(Uri.EscapeDataString("id[ASC]"));
        if (query.Status is not null)
        {
            path.Append("&status=").Append(subscriptionStatuses.Contains(query.Status)
                ? query.Status
                : throw new ArgumentException("The status filter is not a Paddle subscription status.", nameof(query)));
        }

        if (query.CustomerId is not null)
        {
            path.Append("&customer_id=").Append(Id(query.CustomerId, nameof(query)));
        }

        path.Append(After(after));
        return GetAsync("ListSubscriptions", path.ToString(), PaddleJsonContext.Default.PaddleListPaddleSubscription, cancellationToken);
    }

    /// <summary>
    /// Finds one event of the event stream by its ID. Paddle has no read-by-ID endpoint, so the client uses only
    /// documented behavior: an event ID is a ULID, so its first characters are the time of the event; the client
    /// lists events oldest first from a few minutes before that time and pages until the exact <c>event_id</c>
    /// matches (or a later ID shows that it is not there). An ID that is not a ULID is searched from 90 days back,
    /// the retention time of Paddle.
    /// </summary>
    /// <param name="eventId">The event ID (<c>evt_…</c>).</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The event, or <see langword="null"/> when it is not in the stream (older than 90 days, or not an event of this account).</returns>
    public async Task<PaddleEvent?> FindEventAsync(string eventId, CancellationToken cancellationToken = default)
    {
        Id(eventId, nameof(eventId));
        var from = (UlidTime(eventId) ?? timeProvider.GetUtcNow() - TimeSpan.FromDays(90)) - TimeSpan.FromMinutes(5);
        string? after = null;
        while (true)
        {
            var page = await ListEventsAsync(from, null, after, cancellationToken).ConfigureAwait(false);
            var events = page.Data ?? [];
            foreach (var paddleEvent in events)
            {
                var order = string.CompareOrdinal(paddleEvent.EventId, eventId);
                if (order == 0)
                {
                    return paddleEvent;
                }

                if (order > 0)
                {
                    return null; // IDs sort by time: the event would be here
                }
            }

            if (!page.HasMore || events.Count == 0)
            {
                return null;
            }

            after = events[^1].EventId;
        }
    }

    // The 48-bit millisecond time of a ULID (10 characters of Crockford base 32), or null when the ID is not a ULID.
    internal static DateTimeOffset? UlidTime(string eventId)
    {
        const string alphabet = "0123456789abcdefghjkmnpqrstvwxyz";
        var separator = eventId.IndexOf('_', StringComparison.Ordinal);
        var ulid = eventId[(separator + 1)..];
        if (separator < 0 || ulid.Length != 26 || ulid[0] > '7')
        {
            return null;
        }

        long milliseconds = 0;
        for (var i = 0; i < 10; i++)
        {
            var value = alphabet.IndexOf(char.ToLowerInvariant(ulid[i]), StringComparison.Ordinal);
            if (value < 0)
            {
                return null;
            }

            milliseconds = (milliseconds << 5) | (uint)value;
        }

        return milliseconds is > 0 and < 253402300799000 ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;
    }

    /// <summary>Lists events from a time, oldest first (<c>GET /events</c>). Page with <paramref name="after"/>.</summary>
    /// <param name="from">The earliest <c>occurred_at</c>. Paddle keeps events for 90 days.</param>
    /// <param name="types">Event types (for example <c>subscription.activated</c>); <see langword="null"/> or empty for all.</param>
    /// <param name="after">The ID of the last event of the previous page, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async Task<PaddleList<PaddleEvent>> ListEventsAsync(
        DateTimeOffset from,
        IReadOnlyCollection<string>? types = null,
        string? after = null,
        CancellationToken cancellationToken = default)
    {
        var path = new StringBuilder("events?per_page=200&order_by=").Append(Uri.EscapeDataString("id[ASC]"))
            .Append("&from=").Append(Uri.EscapeDataString(from.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
        if (types is { Count: > 0 })
        {
            if (types.Count > MaxEventTypes)
            {
                throw new ArgumentException("At most 50 event types.", nameof(types));
            }

            foreach (var type in types)
            {
                if (!IsEventType(type))
                {
                    throw new ArgumentException("An event type is not valid.", nameof(types));
                }
            }

            path.Append("&event_type=").Append(Uri.EscapeDataString(string.Join(',', types)));
        }

        path.Append(After(after));
        var page = await GetAsync("ListEvents", path.ToString(), PaddleJsonContext.Default.PaddleListPaddleEventEnvelope, cancellationToken)
            .ConfigureAwait(false);
        return new PaddleList<PaddleEvent>
        {
            Data = page.Data?.Where(e => e is not null).Select(e => ToEvent(e, "ListEvents")).ToArray() ?? [],
            Meta = page.Meta,
        };
    }

    private static PaddleEvent ToEvent(PaddleEventEnvelope envelope, string operation) =>
        PaddleEventReader.Read(envelope)
            ?? throw new StoreApiException(Store.Paddle, $"Paddle API {operation} returned an event that is not valid.", isTransient: false);

    private static bool IsEventType(string? type) =>
        !string.IsNullOrEmpty(type) && type.Length <= 100 && type.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '.');

    private static string After(string? after) =>
        after is null ? "" : "&after=" + Id(after, nameof(after));

    private static string Id(string? value, string name) =>
        PaddleIds.IsValid(value)
            ? Uri.EscapeDataString(value!)
            : throw new ArgumentException("The value is not a Paddle ID.", name);

    private async Task<T> DataAsync<T>(string operation, string pathAndQuery, JsonTypeInfo<PaddleDataEnvelope<T>> typeInfo, CancellationToken cancellationToken)
        where T : class
    {
        var envelope = await GetAsync(operation, pathAndQuery, typeInfo, cancellationToken).ConfigureAwait(false);
        return envelope.Data
            ?? throw new StoreApiException(Store.Paddle, $"Paddle API {operation} returned no data.", isTransient: false);
    }

    private async Task<T> GetAsync<T>(string operation, string pathAndQuery, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(options.ApiKey))
        {
            throw new StoreConfigurationException("PaddleOptions.ApiKey is not set.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(options.EffectiveApiBaseUrl.AbsoluteUri.TrimEnd('/') + "/" + pathAndQuery, UriKind.Absolute));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.Add(userAgent);
        request.Headers.TryAddWithoutValidation("Paddle-Version", options.ApiVersion.ToString(CultureInfo.InvariantCulture));
        if (pathAndQuery.Contains('?', StringComparison.Ordinal))
        {
            request.Headers.TryAddWithoutValidation("Skip-Count", "true"); // no count query for a list
        }

        var started = timeProvider.GetTimestamp();
        byte[] body;
        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var error = response.IsSuccessStatusCode ? null : ReadError(body);
            var elapsed = Elapsed(started);
            var requestId = error?.Meta?.RequestId;
            PaddleLog.ApiCallCompleted(logger, operation, status, elapsed, requestId);
            if (!response.IsSuccessStatusCode)
            {
                throw Failure(operation, response, status, error);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException e)
        {
            throw Timeout(operation, started, e);
        }
        catch (Exception e) when (HostTimeout.Is(e))
        {
            throw Timeout(operation, started, e);
        }
        catch (HttpRequestException e)
        {
            PaddleLog.ApiCallFailed(logger, operation, "network error", Elapsed(started));
            throw new StoreApiException(Store.Paddle, $"Paddle API {operation} failed with a network error.", isTransient: true, inner: e);
        }

        try
        {
            return (body.Length == 0 ? default : JsonSerializer.Deserialize(body, typeInfo))
                ?? throw new StoreApiException(Store.Paddle, $"Paddle API {operation} returned an empty body.", isTransient: false);
        }
        catch (JsonException e)
        {
            throw new StoreApiException(Store.Paddle, $"Paddle API {operation} returned a body that is not valid.", isTransient: false, inner: e);
        }
    }

    private StoreApiException Timeout(string operation, long started, Exception e)
    {
        PaddleLog.ApiCallFailed(logger, operation, "timeout", Elapsed(started));
        return new StoreApiException(Store.Paddle, $"Paddle API {operation} timed out.", isTransient: true, inner: e);
    }

    private StoreApiException Failure(string operation, HttpResponseMessage response, int status, Models.PaddleErrorResponse? error)
    {
        var code = !string.IsNullOrEmpty(error?.Error?.Code) ? error.Error.Code : error?.Error?.Type;
        var transient = status is 408 or 429 or >= 500;
        var message = new StringBuilder("Paddle API ").Append(operation).Append(" returned HTTP ").Append(status.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(code))
        {
            message.Append(" (").Append(code).Append(')');
        }

        message.Append('.');
        if (status is 401 or 403)
        {
            message.Append(" Check the key, its permissions and that it belongs to PaddleOptions.Environment.");
        }

        return new StoreApiException(Store.Paddle, message.ToString(), transient, status, code, transient ? RetryAfter(response.Headers.RetryAfter) : null);
    }

    private static Models.PaddleErrorResponse? ReadError(byte[] body)
    {
        if (body.Length == 0)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(body, PaddleJsonContext.Default.PaddleErrorResponse);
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
