using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.Stripe.Api;
using StoreBilling.Stripe.Logging;
using StoreBilling.Stripe.Serialization;

namespace StoreBilling.Stripe;

/// <summary>
/// A read-only client for the Stripe API: subscriptions, Checkout Sessions, PaymentIntents and
/// disputes. Every request is a GET with <c>Stripe-Version</c> set to <see cref="StripeOptions.ApiVersion"/>,
/// so the account default version does not change what the library reads.
/// </summary>
/// <remarks>
/// <para>
/// The client does not retry. GET requests are safe to repeat, so a host resilience handler is safe;
/// <see cref="StoreApiException.IsTransient"/> tells which failures a retry can fix (408, 429, 5xx,
/// timeouts and network errors, or what the <c>Stripe-Should-Retry</c> header says). A 401 or 403
/// means that the key is wrong or that a restricted key has no read permission for the resource.
/// </para>
/// <para>The key, the request URI (it holds IDs and filters) and the bodies are never logged.</para>
/// </remarks>
public sealed class StripeApiClient
{
    private const string ShouldRetryHeader = "Stripe-Should-Retry";
    private const string RequestIdHeader = "Request-Id";
    private const int MaxEventTypes = 20;

    private static readonly ProductInfoHeaderValue userAgent = new(
        "StoreBilling.Stripe",
        typeof(StripeApiClient).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");

    private static readonly HashSet<string> subscriptionStatuses = new(StringComparer.Ordinal)
    {
        "all", "ended", "active", "canceled", "incomplete", "incomplete_expired", "past_due", "paused", "trialing", "unpaid",
    };

    private readonly HttpClient httpClient;
    private readonly StripeOptions options;
    private readonly TimeProvider timeProvider;
    private readonly ILogger logger;

    /// <summary>Creates the client. When you use dependency injection, call <c>AddStripe</c> instead.</summary>
    /// <param name="httpClient">The HTTP client. The client does not dispose it.</param>
    /// <param name="options">The Stripe options. <see cref="StripeOptions.SecretKey"/> is required for a call.</param>
    /// <param name="timeProvider">The clock for the call durations and <c>Retry-After</c> dates.</param>
    /// <param name="logger">The logger.</param>
    public StripeApiClient(HttpClient httpClient, IOptions<StripeOptions> options, TimeProvider timeProvider, ILogger<StripeApiClient> logger)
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

    /// <summary>The clock of the client. The verifier reads the observed time of a snapshot from it, before the API call.</summary>
    internal TimeProvider TimeProvider => timeProvider;

    /// <summary>Gets a subscription with its latest invoice (<c>GET /v1/subscriptions/{id}?expand[]=latest_invoice</c>).</summary>
    /// <param name="subscriptionId">The subscription ID (<c>sub_…</c>).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The subscription.</returns>
    /// <exception cref="ArgumentException">The ID is not a Stripe ID.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The key is not set.</exception>
    public Task<StripeSubscription> GetSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken = default) =>
        GetAsync(
            "GetSubscription",
            "v1/subscriptions/" + Id(subscriptionId, nameof(subscriptionId)) + "?expand[]=latest_invoice",
            StripeJsonContext.Default.StripeSubscription,
            cancellationToken);

    /// <summary>Gets a Checkout Session with its line items (<c>GET /v1/checkout/sessions/{id}?expand[]=line_items</c>).</summary>
    /// <param name="sessionId">The session ID (<c>cs_…</c>).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The session.</returns>
    /// <exception cref="ArgumentException">The ID is not a Stripe ID.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The key is not set.</exception>
    public Task<StripeCheckoutSession> GetCheckoutSessionAsync(string sessionId, CancellationToken cancellationToken = default) =>
        GetAsync(
            "GetCheckoutSession",
            "v1/checkout/sessions/" + Id(sessionId, nameof(sessionId)) + "?expand[]=line_items",
            StripeJsonContext.Default.StripeCheckoutSession,
            cancellationToken);

    /// <summary>
    /// Finds the Checkout Session that created a subscription (<c>sub_…</c>) or a PaymentIntent
    /// (<c>pi_…</c>), with its line items (<c>GET /v1/checkout/sessions?subscription=…</c> or
    /// <c>?payment_intent=…</c>, <c>limit=1</c>).
    /// </summary>
    /// <param name="objectId">The subscription ID or the PaymentIntent ID.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The session, or <see langword="null"/> when the object was not created through Checkout.</returns>
    /// <exception cref="ArgumentException">The ID is not a subscription or a PaymentIntent ID.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The key is not set.</exception>
    public async Task<StripeCheckoutSession?> FindCheckoutSessionAsync(string objectId, CancellationToken cancellationToken = default)
    {
        var id = Id(objectId, nameof(objectId));
        var filter = id.StartsWith("sub_", StringComparison.Ordinal) ? "subscription"
            : id.StartsWith("pi_", StringComparison.Ordinal) ? "payment_intent"
            : throw new ArgumentException("The ID must be a subscription (sub_) or a PaymentIntent (pi_) ID.", nameof(objectId));
        var page = await GetAsync(
            "FindCheckoutSession",
            "v1/checkout/sessions?" + filter + "=" + id + "&limit=1&expand[]=data.line_items",
            StripeJsonContext.Default.StripeListStripeCheckoutSession,
            cancellationToken).ConfigureAwait(false);
        return page.Data?.FirstOrDefault(s => s is not null);
    }

    /// <summary>
    /// Gets one page of the line items of a Checkout Session (<c>GET /v1/checkout/sessions/{id}/line_items</c>,
    /// 100 per page). The <c>line_items</c> field of a session holds only the first items; read the rest
    /// here while <see cref="StripeList{T}.HasMore"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="sessionId">The session ID (<c>cs_…</c>).</param>
    /// <param name="startingAfter">The ID of the last line item of the previous page (<c>li_…</c>), or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>One page of line items.</returns>
    /// <exception cref="ArgumentException">An ID is not a Stripe ID.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The key is not set.</exception>
    public Task<StripeList<StripeLineItem>> ListCheckoutSessionLineItemsAsync(
        string sessionId,
        string? startingAfter = null,
        CancellationToken cancellationToken = default) =>
        GetAsync(
            "ListCheckoutSessionLineItems",
            "v1/checkout/sessions/" + Id(sessionId, nameof(sessionId)) + "/line_items?limit=100" + StartingAfter(startingAfter),
            StripeJsonContext.Default.StripeListStripeLineItem,
            cancellationToken);

    /// <summary>
    /// Gets one page of the items of a subscription (<c>GET /v1/subscription_items?subscription={id}</c>,
    /// 100 per page). The <c>items</c> field of a subscription can hold only the first items; read the
    /// rest here while <see cref="StripeList{T}.HasMore"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="subscriptionId">The subscription ID (<c>sub_…</c>).</param>
    /// <param name="startingAfter">The ID of the last item of the previous page (<c>si_…</c>), or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>One page of subscription items.</returns>
    /// <exception cref="ArgumentException">An ID is not a Stripe ID.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The key is not set.</exception>
    public Task<StripeList<StripeSubscriptionItem>> ListSubscriptionItemsAsync(
        string subscriptionId,
        string? startingAfter = null,
        CancellationToken cancellationToken = default) =>
        GetAsync(
            "ListSubscriptionItems",
            "v1/subscription_items?subscription=" + Id(subscriptionId, nameof(subscriptionId)) + "&limit=100" + StartingAfter(startingAfter),
            StripeJsonContext.Default.StripeListStripeSubscriptionItem,
            cancellationToken);

    /// <summary>Gets a PaymentIntent with its latest charge (<c>GET /v1/payment_intents/{id}?expand[]=latest_charge</c>).</summary>
    /// <param name="paymentIntentId">The PaymentIntent ID (<c>pi_…</c>).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The PaymentIntent.</returns>
    /// <exception cref="ArgumentException">The ID is not a Stripe ID.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The key is not set.</exception>
    public Task<StripePaymentIntent> GetPaymentIntentAsync(string paymentIntentId, CancellationToken cancellationToken = default) =>
        GetAsync(
            "GetPaymentIntent",
            "v1/payment_intents/" + Id(paymentIntentId, nameof(paymentIntentId)) + "?expand[]=latest_charge",
            StripeJsonContext.Default.StripePaymentIntent,
            cancellationToken);

    /// <summary>Lists the disputes of a PaymentIntent (<c>GET /v1/disputes?payment_intent={id}</c>, up to 100).</summary>
    /// <param name="paymentIntentId">The PaymentIntent ID (<c>pi_…</c>).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The disputes.</returns>
    /// <exception cref="ArgumentException">The ID is not a Stripe ID.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The key is not set.</exception>
    public async Task<IReadOnlyList<StripeDispute>> ListDisputesAsync(string paymentIntentId, CancellationToken cancellationToken = default)
    {
        var page = await GetAsync(
            "ListDisputes",
            "v1/disputes?payment_intent=" + Id(paymentIntentId, nameof(paymentIntentId)) + "&limit=100",
            StripeJsonContext.Default.StripeListStripeDispute,
            cancellationToken).ConfigureAwait(false);
        return page.Data?.Where(d => d is not null).ToArray() ?? [];
    }

    /// <summary>
    /// Gets one page of subscriptions with their latest invoices (<c>GET /v1/subscriptions</c>, 100 per
    /// page). Pass the ID of the last subscription of a page as <paramref name="startingAfter"/> while
    /// <see cref="StripeList{T}.HasMore"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="query">The filters.</param>
    /// <param name="startingAfter">The ID of the last subscription of the previous page, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>One page of subscriptions.</returns>
    /// <exception cref="ArgumentException">A filter or <paramref name="startingAfter"/> is not valid.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The key is not set.</exception>
    public Task<StripeList<StripeSubscription>> ListSubscriptionsAsync(
        StripeSubscriptionQuery query,
        string? startingAfter = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!subscriptionStatuses.Contains(query.Status ?? ""))
        {
            throw new ArgumentException("The status filter is not a Stripe subscription status.", nameof(query));
        }

        var path = new StringBuilder("v1/subscriptions?status=").Append(query.Status).Append("&limit=100&expand[]=data.latest_invoice");
        if (query.CustomerId is not null)
        {
            path.Append("&customer=").Append(Id(query.CustomerId, nameof(query)));
        }

        if (query.CreatedAfter is { } created)
        {
            path.Append("&created[gte]=").Append(created.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        }

        path.Append(StartingAfter(startingAfter));

        return GetAsync("ListSubscriptions", path.ToString(), StripeJsonContext.Default.StripeListStripeSubscription, cancellationToken);
    }

    /// <summary>
    /// Finds the invoice payment of a PaymentIntent, with its invoice
    /// (<c>GET /v1/invoice_payments?payment[type]=payment_intent&amp;payment[payment_intent]={id}</c>,
    /// <c>expand[]=data.invoice</c>). The invoice of a subscription names the subscription in
    /// <see cref="StripeInvoice.Parent"/>. A restricted key needs read access to invoices.
    /// </summary>
    /// <param name="paymentIntentId">The PaymentIntent ID (<c>pi_…</c>).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The invoice payment, or <see langword="null"/> when the payment is not for an invoice.</returns>
    /// <exception cref="ArgumentException">The ID is not a Stripe ID.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The key is not set.</exception>
    public async Task<StripeInvoicePayment?> FindInvoicePaymentAsync(string paymentIntentId, CancellationToken cancellationToken = default)
    {
        var page = await GetAsync(
            "FindInvoicePayment",
            "v1/invoice_payments?payment[type]=payment_intent&payment[payment_intent]=" + Id(paymentIntentId, nameof(paymentIntentId))
                + "&limit=1&expand[]=data.invoice",
            StripeJsonContext.Default.StripeListStripeInvoicePayment,
            cancellationToken).ConfigureAwait(false);
        return page.Data?.FirstOrDefault(p => p is not null);
    }

    /// <summary>
    /// Gets an event (<c>GET /v1/events/{id}</c>). The request is authenticated with the key, so the event
    /// needs no signature. Its payload keeps the API version of the event, not <see cref="StripeOptions.ApiVersion"/>.
    /// </summary>
    /// <param name="eventId">The event ID (<c>evt_…</c>).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The event.</returns>
    /// <exception cref="ArgumentException">The ID is not a Stripe ID.</exception>
    /// <exception cref="StoreApiException">The request failed, or the body is not a valid event.</exception>
    /// <exception cref="StoreConfigurationException">The key is not set.</exception>
    public async Task<StripeEvent> GetEventAsync(string eventId, CancellationToken cancellationToken = default)
    {
        var envelope = await GetAsync(
            "GetEvent",
            "v1/events/" + Id(eventId, nameof(eventId)),
            StripeJsonContext.Default.StripeEventEnvelope,
            cancellationToken).ConfigureAwait(false);
        return ToEvent(envelope, "GetEvent");
    }

    /// <summary>
    /// Gets one page of events, newest first (<c>GET /v1/events?created[gte]=…</c>, 100 per page). Stripe
    /// keeps events for 30 days. Pass the ID of the last event of a page as <paramref name="startingAfter"/>
    /// while <see cref="StripeList{T}.HasMore"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="createdAfter">The earliest creation time (inclusive).</param>
    /// <param name="types">Up to 20 exact event types, or <see langword="null"/> for all types. Stripe takes no <c>*</c> wildcard in this filter.</param>
    /// <param name="startingAfter">The ID of the last event of the previous page, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>One page of events.</returns>
    /// <exception cref="ArgumentException">More than 20 types, a type that is not valid (also one with <c>*</c>), or an ID that is not a Stripe ID.</exception>
    /// <exception cref="StoreApiException">The request failed, or an event in the body is not valid.</exception>
    /// <exception cref="StoreConfigurationException">The key is not set.</exception>
    public async Task<StripeList<StripeEvent>> ListEventsAsync(
        DateTimeOffset createdAfter,
        IReadOnlyCollection<string>? types = null,
        string? startingAfter = null,
        CancellationToken cancellationToken = default)
    {
        var path = new StringBuilder("v1/events?created[gte]=")
            .Append(Math.Max(0, createdAfter.ToUnixTimeSeconds()).ToString(CultureInfo.InvariantCulture))
            .Append("&limit=100");
        if (types is { Count: > 0 })
        {
            if (types.Count > MaxEventTypes)
            {
                throw new ArgumentException("Stripe accepts at most 20 event types.", nameof(types));
            }

            foreach (var type in types)
            {
                if (!IsEventType(type))
                {
                    throw new ArgumentException("An event type is not valid.", nameof(types));
                }

                path.Append("&types[]=").Append(Uri.EscapeDataString(type));
            }
        }

        path.Append(StartingAfter(startingAfter));
        var page = await GetAsync("ListEvents", path.ToString(), StripeJsonContext.Default.StripeListStripeEventEnvelope, cancellationToken)
            .ConfigureAwait(false);
        return new StripeList<StripeEvent>
        {
            Data = page.Data?.Where(e => e is not null).Select(e => ToEvent(e, "ListEvents")).ToArray() ?? [],
            HasMore = page.HasMore,
        };
    }

    private static StripeEvent ToEvent(StripeEventEnvelope envelope, string operation) =>
        StripeEventReader.Read(envelope, out _)
            ?? throw new StoreApiException(Store.Stripe, $"Stripe API {operation} returned an event that is not valid.", isTransient: false);

    /// <summary>An exact event type such as <c>customer.subscription.updated</c>. The <c>types</c> filter takes no wildcard.</summary>
    private static bool IsEventType(string? type) =>
        !string.IsNullOrEmpty(type) && type.Length <= 100 && type.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '.');

    private static string StartingAfter(string? startingAfter) =>
        startingAfter is null ? "" : "&starting_after=" + Id(startingAfter, nameof(startingAfter));

    /// <summary>Checks the ID shape (<c>^[a-z]+_[A-Za-z0-9_]+$</c>, at most 255 characters) and URL-encodes it.</summary>
    private static string Id(string? value, string name) =>
        StripeIds.IsValid(value)
            ? Uri.EscapeDataString(value!)
            : throw new ArgumentException("The value is not a Stripe ID.", name);

    private async Task<T> GetAsync<T>(string operation, string pathAndQuery, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(options.SecretKey))
        {
            throw new StoreConfigurationException("StripeOptions.SecretKey is not set.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(options.ApiBaseUrl.AbsoluteUri.TrimEnd('/') + "/" + pathAndQuery, UriKind.Absolute));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.SecretKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.Add(userAgent);
        request.Headers.TryAddWithoutValidation("Stripe-Version", options.ApiVersion);

        var started = timeProvider.GetTimestamp();
        byte[] body;
        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var elapsed = Elapsed(started);
            var requestId = Header(response, RequestIdHeader);
            StripeLog.ApiCallCompleted(logger, operation, status, elapsed, requestId);
            if (!response.IsSuccessStatusCode)
            {
                throw Failure(operation, response, status, body);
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
            var elapsed = Elapsed(started);
            StripeLog.ApiCallFailed(logger, operation, "network error", elapsed);
            throw new StoreApiException(Store.Stripe, $"Stripe API {operation} failed with a network error.", isTransient: true, inner: e);
        }

        try
        {
            return (body.Length == 0 ? default : JsonSerializer.Deserialize(body, typeInfo))
                ?? throw new StoreApiException(Store.Stripe, $"Stripe API {operation} returned an empty body.", isTransient: false);
        }
        catch (JsonException e)
        {
            throw new StoreApiException(Store.Stripe, $"Stripe API {operation} returned a body that is not valid.", isTransient: false, inner: e);
        }
    }

    private StoreApiException Timeout(string operation, long started, Exception e)
    {
        var elapsed = Elapsed(started);
        StripeLog.ApiCallFailed(logger, operation, "timeout", elapsed);
        return new StoreApiException(Store.Stripe, $"Stripe API {operation} timed out.", isTransient: true, inner: e);
    }

    private StoreApiException Failure(string operation, HttpResponseMessage response, int status, byte[] body)
    {
        var errorCode = ReadErrorCode(body);
        var transient = Header(response, ShouldRetryHeader) switch
        {
            "true" => true,
            "false" => false,
            _ => status is 408 or 429 or >= 500,
        };
        var message = new StringBuilder("Stripe API ").Append(operation).Append(" returned HTTP ").Append(status.ToString(CultureInfo.InvariantCulture));
        if (errorCode is not null)
        {
            message.Append(" (").Append(errorCode).Append(')');
        }

        message.Append('.');
        if (status is 401 or 403)
        {
            message.Append(" Check the key and its permissions: a restricted key needs read access to the resource.");
        }

        return new StoreApiException(Store.Stripe, message.ToString(), transient, status, errorCode, transient ? RetryAfter(response.Headers.RetryAfter) : null);
    }

    /// <summary>Returns <c>error.code</c>, else <c>error.type</c>, else <see langword="null"/>. Never the message: it can repeat request values.</summary>
    private static string? ReadErrorCode(byte[] body)
    {
        if (body.Length == 0)
        {
            return null;
        }

        try
        {
            var error = JsonSerializer.Deserialize(body, StripeJsonContext.Default.StripeErrorResponse)?.Error;
            return !string.IsNullOrEmpty(error?.Code) ? error.Code : (string.IsNullOrEmpty(error?.Type) ? null : error.Type);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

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
