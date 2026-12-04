using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Time.Testing;

namespace StoreBilling.Stripe.Tests.Fakes;

/// <summary>
/// Builds synthetic, signed Stripe webhooks. Every secret and key is made at run time; the IDs have
/// the real shapes but belong to no account.
/// </summary>
internal sealed class StripeWebhook
{
    public const string EventId = "evt_1QaBcD2eFgH3iJ4k";
    public const string SubscriptionId = "sub_1QaBcD2eFgH3iJ4k";
    public const string CustomerId = "cus_QaBcD2eFgH3iJ4";
    public const string PaymentIntentId = "pi_3QaBcD2eFgH3iJ4k";
    public const string SessionId = "cs_test_a1B2c3D4e5";
    public const string InvoiceId = "in_1QaBcD2eFgH3iJ4k";
    public const string ChargeId = "ch_3QaBcD2eFgH3iJ4k";
    public const string DisputeId = "dp_1QaBcD2eFgH3iJ4k";
    public const string RefundId = "re_3QaBcD2eFgH3iJ4k";
    public const string ApiVersion = "2026-11-18.endive";

    public static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    public StripeWebhook(bool live = false)
    {
        Secret = NewSecret();
        Options = new StripeOptions { SecretKey = Key(live ? "rk_live_" : "rk_test_") };
        Options.WebhookSecrets.Add(Secret);
    }

    public string Secret { get; }

    public StripeOptions Options { get; }

    public FakeTimeProvider Clock { get; } = new(Now);

    public ListLogger<StripeWebhookVerifier> VerifierLog { get; } = new();

    public ListLogger<StripeNotificationParser> ParserLog { get; } = new();

    public StripeWebhookVerifier Verifier() => new(Microsoft.Extensions.Options.Options.Create(Options), Clock, VerifierLog);

    /// <summary>The parser. Without a handler, any API call fails the test: <c>Parse</c> must make none.</summary>
    public StripeNotificationParser Parser(HttpMessageHandler? handler = null)
    {
        handler ??= FakeStripeHandler.Throws(new InvalidOperationException("Parse must not call the Stripe API."));
        var client = StripeApi.Client(handler, Options, Clock);
        var verifier = new StripeVerifier(client, Microsoft.Extensions.Options.Options.Create(Options), VerifierStateLog);
        return new(Verifier(), client, verifier, ParserLog);
    }

    public ListLogger<StripeVerifier> VerifierStateLog { get; } = new();

    /// <summary>A key with a prefix and 24 filler characters; never a real key.</summary>
    public static string Key(string prefix) => prefix + new string('0', 24);

    public static string NewSecret() => "whsec_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public static long UnixNow => Now.ToUnixTimeSeconds();

    public static string Sign(string secret, long t, byte[] body)
    {
        var prefix = Encoding.UTF8.GetBytes(t.ToString(CultureInfo.InvariantCulture) + ".");
        var payload = new byte[prefix.Length + body.Length];
        prefix.CopyTo(payload, 0);
        body.CopyTo(payload, prefix.Length);
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload)).ToLowerInvariant();
    }

    public string Header(byte[] body, long? t = null) => Header(Secret, body, t);

    public static string Header(string secret, byte[] body, long? t = null)
    {
        var time = t ?? UnixNow;
        return $"t={time.ToString(CultureInfo.InvariantCulture)},v1={Sign(secret, time, body)}";
    }

    /// <summary>An event envelope as Stripe sends it.</summary>
    public static byte[] Event(
        string type,
        string dataObject,
        string? previousAttributes = null,
        bool livemode = false,
        string? account = null,
        string id = EventId)
    {
        var previous = previousAttributes is null ? "" : $",\"previous_attributes\":{previousAttributes}";
        var accountField = account is null ? "" : $"\"account\":\"{account}\",";
        var json = $$"""
            {"id":"{{id}}","object":"event",{{accountField}}"api_version":"{{ApiVersion}}","created":{{UnixNow - 2}},"data":{"object":{{dataObject}}{{previous}}},"livemode":{{(livemode ? "true" : "false")}},"pending_webhooks":1,"request":{"id":null,"idempotency_key":null},"type":"{{type}}"}
            """;
        return Encoding.UTF8.GetBytes(json);
    }

    public static string Subscription(string status = "active", bool cancelAtPeriodEnd = false, string cancelAt = "null") => $$"""
        {"id":"{{SubscriptionId}}","object":"subscription","cancel_at":{{cancelAt}},"cancel_at_period_end":{{(cancelAtPeriodEnd ? "true" : "false")}},"customer":"{{CustomerId}}","items":{"object":"list","data":[{"id":"si_QaBcD2eFgH3iJ4","object":"subscription_item","current_period_end":1767520800,"price":{"id":"price_1QaBcD2eFgH3iJ4k","object":"price","product":"prod_QaBcD2eFgH3iJ4"},"quantity":1}]},"latest_invoice":"{{InvoiceId}}","livemode":false,"metadata":{"account_token":"user-0001"},"status":"{{status}}"}
        """;

    public static byte[] Body(string text) => Encoding.UTF8.GetBytes(text);
}

/// <summary>Log helpers for tests.</summary>
internal static class LoggerExtensions
{
    public static bool HasEvent<T>(this ListLogger<T> logger, int eventId) => logger.Entries.Any(e => e.EventId.Id == eventId);
}
