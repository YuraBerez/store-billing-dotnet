using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace StoreBilling.Stripe.Tests.Fakes;

/// <summary>Synthetic Stripe objects with the real ID shapes, and builders for the client and the verifier.</summary>
internal static class StripeApi
{
    public const string SubscriptionId = "sub_1QaBcD2eFgH3iJ4k";
    public const string PaymentIntentId = "pi_3QaBcD2eFgH3iJ4k";
    public const string TestSessionId = "cs_test_a1B2c3D4e5";
    public const string LiveSessionId = "cs_live_a1B2c3D4e5";
    public const string InvoiceId = "in_1QaBcD2eFgH3iJ4k";
    public const string ChargeId = "ch_3QaBcD2eFgH3iJ4k";
    public const string DisputeId = "dp_1QaBcD2eFgH3iJ4k";
    public const string CustomerId = "cus_QaBcD2eFgH3iJ4";
    public const string ProductId = "prod_QaBcD2eFgH3iJ4";
    public const string PriceId = "price_1QaBcD2eFgH3iJ4k";
    public const string MetadataToken = "acct-metadata-0001";
    public const string ReferenceToken = "acct-reference-0002";

    public static readonly string TestKey = StripeWebhook.Key("rk_test_");
    public static readonly string LiveKey = StripeWebhook.Key("rk_live_");

    // 2026-12-04T10:00:00Z and later times as Unix seconds.
    public const long Start = 1_764_842_400;
    public const long PeriodEnd = Start + (30 * 86_400);

    public static DateTimeOffset At(long unixSeconds) => DateTimeOffset.FromUnixTimeSeconds(unixSeconds);

    public static StripeOptions Options(string? key = null)
    {
        var options = new StripeOptions { SecretKey = key ?? TestKey };
        options.WebhookSecrets.Add(StripeWebhook.NewSecret());
        return options;
    }

    public static StripeApiClient Client(
        HttpMessageHandler handler,
        StripeOptions? options = null,
        TimeProvider? timeProvider = null,
        ILogger<StripeApiClient>? logger = null,
        TimeSpan? timeout = null)
    {
        var httpClient = new HttpClient(handler);
        if (timeout is { } limit)
        {
            httpClient.Timeout = limit;
        }

        return new StripeApiClient(
            httpClient,
            Microsoft.Extensions.Options.Options.Create(options ?? Options()),
            timeProvider ?? new FakeTimeProvider(StripeWebhook.Now),
            logger ?? new ListLogger<StripeApiClient>());
    }

    public static StripeVerifier Verifier(
        HttpMessageHandler handler,
        StripeOptions? options = null,
        TimeProvider? timeProvider = null,
        ListLogger<StripeVerifier>? logger = null)
    {
        options ??= Options();
        return new StripeVerifier(
            Client(handler, options, timeProvider),
            Microsoft.Extensions.Options.Options.Create(options),
            logger ?? new ListLogger<StripeVerifier>());
    }

    public static string Metadata(string? token) => token is null ? "{}" : $$"""{"account_token":"{{token}}" }""";

    public static string Item(
        string price = PriceId,
        string product = ProductId,
        long periodEnd = PeriodEnd,
        int quantity = 1,
        string unitAmount = "999",
        string currency = "usd",
        string id = "si_QaBcD2eFgH3iJ4") => $$"""
        {"id":"{{id}}","object":"subscription_item","quantity":{{quantity}},
         "current_period_start":{{Start}},"current_period_end":{{periodEnd}},
         "price":{"id":"{{price}}","object":"price","product":"{{product}}","unit_amount":{{unitAmount}},"currency":"{{currency}}" } }
        """;

    public static string Invoice(string nextPaymentAttempt = "null", string collectionMethod = "charge_automatically") => $$"""
        {"id":"{{InvoiceId}}","object":"invoice","status":"open","next_payment_attempt":{{nextPaymentAttempt}},"collection_method":"{{collectionMethod}}" }
        """;

    public static string Subscription(
        string status = "active",
        string? items = null,
        string? latestInvoice = null,
        string metadata = "{}",
        bool livemode = false,
        bool cancelAtPeriodEnd = false,
        string cancelAt = "null",
        string endedAt = "null",
        string trialEnd = "null",
        string discounts = "[]",
        string collectionMethod = "charge_automatically",
        string id = SubscriptionId,
        bool itemsHaveMore = false) => $$"""
        {"id":"{{id}}","object":"subscription","status":"{{status}}","customer":"{{CustomerId}}",
         "collection_method":"{{collectionMethod}}","cancel_at_period_end":{{(cancelAtPeriodEnd ? "true" : "false")}},
         "cancel_at":{{cancelAt}},"canceled_at":null,"ended_at":{{endedAt}},"start_date":{{Start}},"trial_end":{{trialEnd}},
         "items":{"object":"list","data":[{{items ?? Item()}}],"has_more":{{(itemsHaveMore ? "true" : "false")}} },
         "latest_invoice":{{latestInvoice ?? Invoice()}},"discounts":{{discounts}},
         "metadata":{{metadata}},"livemode":{{(livemode ? "true" : "false")}},"unknown_future_field":{"x":1} }
        """;

    public static string Session(
        string mode = "subscription",
        string status = "complete",
        string paymentStatus = "paid",
        string? clientReferenceId = null,
        string subscription = "\"" + SubscriptionId + "\"",
        string paymentIntent = "null",
        string? lineItems = null,
        bool livemode = false,
        string id = TestSessionId,
        bool lineItemsHaveMore = false) => $$"""
        {"id":"{{id}}","object":"checkout.session","mode":"{{mode}}","status":"{{status}}","payment_status":"{{paymentStatus}}",
         "client_reference_id":{{(clientReferenceId is null ? "null" : "\"" + clientReferenceId + "\"")}},
         "subscription":{{subscription}},"payment_intent":{{paymentIntent}},"metadata":{},
         "line_items":{"object":"list","data":[{{lineItems ?? LineItem()}}],"has_more":{{(lineItemsHaveMore ? "true" : "false")}} },
         "livemode":{{(livemode ? "true" : "false")}} }
        """;

    public static string LineItem(string price = PriceId, string product = ProductId, int quantity = 1, string id = "li_1QaBcD2eFgH3iJ4k") => $$"""
        {"id":"{{id}}","object":"item","quantity":{{quantity}},
         "price":{"id":"{{price}}","object":"price","product":"{{product}}","unit_amount":1999,"currency":"eur"} }
        """;

    public static string SessionList(params string[] sessions) =>
        $$"""{"object":"list","data":[{{string.Join(',', sessions)}}],"has_more":false,"url":"/v1/checkout/sessions"}""";

    public static string Charge(long amount = 1999, long amountRefunded = 0, bool refunded = false, bool disputed = false) => $$"""
        {"id":"{{ChargeId}}","object":"charge","amount":{{amount}},"amount_refunded":{{amountRefunded}},
         "refunded":{{(refunded ? "true" : "false")}},"disputed":{{(disputed ? "true" : "false")}},
         "payment_intent":"{{PaymentIntentId}}","created":{{Start + 5}} }
        """;

    public static string PaymentIntent(
        string status = "succeeded",
        string? latestCharge = null,
        string metadata = "{}",
        bool livemode = false) => $$"""
        {"id":"{{PaymentIntentId}}","object":"payment_intent","status":"{{status}}","amount":1999,"currency":"eur",
         "latest_charge":{{latestCharge ?? Charge()}},"metadata":{{metadata}},"livemode":{{(livemode ? "true" : "false")}},"created":{{Start}} }
        """;

    public static string Page(bool hasMore, params string[] items) =>
        $$"""{"object":"list","data":[{{string.Join(',', items)}}],"has_more":{{(hasMore ? "true" : "false")}} }""";

    public static string Disputes(params string[] statuses) =>
        $$"""{"object":"list","data":[{{string.Join(',', statuses.Select(s => $$"""{"id":"{{DisputeId}}","object":"dispute","status":"{{s}}","payment_intent":"{{PaymentIntentId}}" }"""))}}],"has_more":false}""";
}
