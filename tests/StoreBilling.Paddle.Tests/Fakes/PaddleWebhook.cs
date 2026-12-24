using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Time.Testing;

namespace StoreBilling.Paddle.Tests.Fakes;

/// <summary>
/// Builds synthetic, signed Paddle webhooks. Every secret is made at run time; the IDs have the
/// real shapes but belong to no account.
/// </summary>
internal sealed class PaddleWebhook
{
    public const string EventId = "evt_01hv8x4k2n3p5q6r7s8t9v0w1x";
    public const string NotificationId = "ntf_01hv8x4k2n3p5q6r7s8t9v0w1x";
    public const string SubscriptionId = "sub_01hv8x4k2n3p5q6r7s8t9v0w1x";

    public static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    public PaddleWebhook()
    {
        Secret = NewSecret();
        Options = new PaddleOptions { Environment = StoreEnvironment.Sandbox, ApiKey = PaddleApi.SandboxKey };
        Options.WebhookSecrets.Add(Secret);
    }

    public string Secret { get; }

    public PaddleOptions Options { get; }

    public FakeTimeProvider Clock { get; } = new(Now);

    public ListLogger<PaddleWebhookVerifier> VerifierLog { get; } = new();

    public PaddleWebhookVerifier Verifier() => new(Microsoft.Extensions.Options.Options.Create(Options), Clock, VerifierLog);

    public ListLogger<PaddleNotificationParser> ParserLog { get; } = new();

    /// <summary>The parser. Without a handler, any API call fails the test: <c>Parse</c> must make none.</summary>
    public PaddleNotificationParser Parser(HttpMessageHandler? handler = null)
    {
        handler ??= FakePaddleHandler.Throws(new InvalidOperationException("Parse must not call the Paddle API."));
        var client = PaddleApi.Client(handler, Options, Clock);
        var verifier = new PaddleVerifier(client, Microsoft.Extensions.Options.Options.Create(Options), new ListLogger<PaddleVerifier>());
        return new(Verifier(), client, verifier, Microsoft.Extensions.Options.Options.Create(Options), ParserLog);
    }

    /// <summary>A signed event with the given type and data object.</summary>
    public (byte[] Body, string Header) Signed(string type, string data)
    {
        var body = Event(type, data);
        return (body, Header(body));
    }

    public static string NewSecret() => "pdl_ntfset_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public static long UnixNow => Now.ToUnixTimeSeconds();

    public static string Sign(string secret, long ts, byte[] body)
    {
        var prefix = Encoding.UTF8.GetBytes(ts.ToString(CultureInfo.InvariantCulture) + ":");
        var payload = new byte[prefix.Length + body.Length];
        prefix.CopyTo(payload, 0);
        body.CopyTo(payload, prefix.Length);
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload)).ToLowerInvariant();
    }

    public string Header(byte[] body, long? ts = null) => Header(Secret, body, ts);

    public static string Header(string secret, byte[] body, long? ts = null)
    {
        var time = ts ?? UnixNow;
        return $"ts={time.ToString(CultureInfo.InvariantCulture)};h1={Sign(secret, time, body)}";
    }

    /// <summary>An event envelope as Paddle sends it.</summary>
    public static byte[] Event(
        string type = "subscription.activated",
        string? data = null,
        string id = EventId,
        string occurredAt = "2026-12-04T09:59:58.123456Z",
        string? notificationId = NotificationId)
    {
        var notification = notificationId is null ? "" : $",\"notification_id\":\"{notificationId}\"";
        data ??= $"{{\"id\":\"{SubscriptionId}\",\"status\":\"active\"}}";
        return Encoding.UTF8.GetBytes(
            $"{{\"event_id\":\"{id}\",\"event_type\":\"{type}\",\"occurred_at\":\"{occurredAt}\"{notification},\"data\":{data}}}");
    }
}
