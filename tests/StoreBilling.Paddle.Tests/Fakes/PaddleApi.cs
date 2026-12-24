using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace StoreBilling.Paddle.Tests.Fakes;

/// <summary>Synthetic Paddle objects with the real ID shapes, and builders for the client and the verifier.</summary>
internal static class PaddleApi
{
    public const string SubscriptionId = "sub_01hv8x4k2n3p5q6r7s8t9v0w1x";
    public const string TransactionId = "txn_01hv8x4k2n3p5q6r7s8t9v0w1x";
    public const string OtherTransactionId = "txn_01hv8x4k2n3p5q6r7s8t9v0w2y";
    public const string AdjustmentId = "adj_01hv8x4k2n3p5q6r7s8t9v0w1x";
    public const string ProductId = "pro_01hv8x4k2n3p5q6r7s8t9v0w1x";
    public const string PriceId = "pri_01hv8x4k2n3p5q6r7s8t9v0w1x";
    public const string CustomerId = "ctm_01hv8x4k2n3p5q6r7s8t9v0w1x";
    public const string Token = "acct-token-0001";
    public const string OtherToken = "acct-token-0002";

    // A synthetic key of the documented prefixes; never real.
    public static readonly string SandboxKey = "pdl_sdbx_apikey_" + new string('a', 26) + "_" + new string('B', 22) + "_c1d";
    public static readonly string LiveKey = "pdl_live_apikey_" + new string('a', 26) + "_" + new string('B', 22) + "_c1d";

    public static readonly DateTimeOffset Start = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset PeriodEnd = Start.AddDays(30);

    public static PaddleOptions Options(StoreEnvironment environment = StoreEnvironment.Sandbox)
    {
        var options = new PaddleOptions
        {
            Environment = environment,
            ApiKey = environment == StoreEnvironment.Sandbox ? SandboxKey : LiveKey,
        };
        options.WebhookSecrets.Add(PaddleWebhook.NewSecret());
        return options;
    }

    public static PaddleApiClient Client(
        HttpMessageHandler handler,
        PaddleOptions? options = null,
        TimeProvider? timeProvider = null,
        ILogger<PaddleApiClient>? logger = null,
        TimeSpan? timeout = null)
    {
        var httpClient = new HttpClient(handler);
        if (timeout is { } limit)
        {
            httpClient.Timeout = limit;
        }

        return new PaddleApiClient(
            httpClient,
            Microsoft.Extensions.Options.Options.Create(options ?? Options()),
            timeProvider ?? new FakeTimeProvider(PaddleWebhook.Now),
            logger ?? new ListLogger<PaddleApiClient>());
    }

    public static PaddleVerifier Verifier(
        HttpMessageHandler handler,
        PaddleOptions? options = null,
        TimeProvider? timeProvider = null,
        ILogger<PaddleVerifier>? logger = null)
    {
        options ??= Options();
        return new PaddleVerifier(
            Client(handler, options, timeProvider),
            Microsoft.Extensions.Options.Options.Create(options),
            logger ?? new ListLogger<PaddleVerifier>());
    }

    private static string Iso(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A <c>{"data": …}</c> response.</summary>
    public static string Data(string json) => $$$"""{"data":{{{json}}},"meta":{"request_id":"req-0001"}}""";

    /// <summary>A list response.</summary>
    public static string List(bool hasMore, params string[] items) =>
        $$$$"""{"data":[{{{{string.Join(',', items)}}}}],"meta":{"request_id":"req-0001","pagination":{"per_page":50,"next":"https://api.paddle.com/x","has_more":{{{{(hasMore ? "true" : "false")}}}},"estimated_total":-1}}}""";

    public static string Item(string status = "active", string product = ProductId, string price = PriceId, int quantity = 1, string amount = "1999", string currency = "USD", string? trialEnds = null)
    {
        var trial = trialEnds is null
            ? "null"
            : "{\"starts_at\":\"" + Iso(Start.AddDays(-14)) + "\",\"ends_at\":\"" + trialEnds + "\"}";
        return $$$$"""{"status":"{{{{status}}}}","quantity":{{{{quantity}}}},"trial_dates":{{{{trial}}}},"price":{"id":"{{{{price}}}}","product_id":"{{{{product}}}}","unit_price":{"amount":"{{{{amount}}}}","currency_code":"{{{{currency}}}}"}}}""";
    }

    public static string Subscription(
        string status = "active",
        string? customToken = Token,
        string customKey = "account_token",
        string? scheduled = null,
        string[]? items = null,
        bool period = true,
        string? canceledAt = null,
        string? pausedAt = null,
        string id = SubscriptionId,
        string? startedAt = null,
        string? firstBilledAt = null,
        string? nextBilledAt = null)
    {
        var custom = customToken is null ? "null" : $$$"""{"{{{customKey}}}":"{{{customToken}}}","other":5}""";
        var change = scheduled is null ? "null" : $$$"""{"action":"{{{scheduled}}}","effective_at":"{{{Iso(PeriodEnd)}}}"}""";
        var billing = period ? $$$"""{"starts_at":"{{{Iso(Start)}}}","ends_at":"{{{Iso(PeriodEnd)}}}"}""" : "null";
        return $$$"""
            {"id":"{{{id}}}","status":"{{{status}}}","currency_code":"USD","customer_id":"{{{CustomerId}}}",
             "started_at":{{{Quote(startedAt ?? Iso(Start))}}},"first_billed_at":{{{Quote(firstBilledAt ?? Iso(Start))}}},"next_billed_at":{{{Quote(nextBilledAt)}}},
             "paused_at":{{{Quote(pausedAt)}}},"canceled_at":{{{Quote(canceledAt)}}},
             "scheduled_change":{{{change}}},"current_billing_period":{{{billing}}},"custom_data":{{{custom}}},
             "items":[{{{string.Join(',', items ?? [Item()])}}}],"unknown_field":{"x":1}}
            """;
    }

    public static string Transaction(
        string status = "completed",
        string? subscriptionId = null,
        string? customToken = Token,
        string id = TransactionId,
        string origin = "web",
        string[]? items = null)
    {
        var custom = customToken is null ? "null" : $$$"""{"account_token":"{{{customToken}}}"}""";
        var sub = subscriptionId is null ? "null" : $"\"{subscriptionId}\"";
        var item = items ?? [$$$"""{"quantity":1,"price":{"id":"{{{PriceId}}}","product_id":"{{{ProductId}}}"}}"""];
        return $$$"""
            {"id":"{{{id}}}","status":"{{{status}}}","origin":"{{{origin}}}","subscription_id":{{{sub}}},"customer_id":"{{{CustomerId}}}",
             "created_at":"{{{Iso(Start)}}}","billed_at":"{{{Iso(Start.AddSeconds(5))}}}","custom_data":{{{custom}}},"items":[{{{string.Join(',', item)}}}]}
            """;
    }

    public static string Adjustment(string action = "refund", string type = "full", string status = "approved", string id = AdjustmentId, string transactionId = TransactionId) =>
        $$$"""{"id":"{{{id}}}","action":"{{{action}}}","type":"{{{type}}}","status":"{{{status}}}","transaction_id":"{{{transactionId}}}","subscription_id":null}""";

    public static string Event(string eventId, string type, string data, string occurredAt = "2026-12-04T10:00:00.5Z") =>
        $$$"""{"event_id":"{{{eventId}}}","event_type":"{{{type}}}","occurred_at":"{{{occurredAt}}}","data":{{{data}}}}""";

    private static string Quote(string? value) => value is null ? "null" : $"\"{value}\"";
}
