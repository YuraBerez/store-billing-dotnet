using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.Paddle.Logging;
using StoreBilling.Paddle.Serialization;
using StoreBilling.Paddle.Verification;

namespace StoreBilling.Paddle;

/// <summary>
/// Verifies the signature of a Paddle webhook. It makes no network call.
/// </summary>
/// <remarks>
/// <para>
/// Paddle signs <c>{ts}:{raw body}</c> with HMAC-SHA256 and the secret of the notification destination,
/// and sends <c>Paddle-Signature: ts=…;h1=…</c>. Pass the body bytes exactly as received: any change,
/// including added white space, breaks the signature. Any matching <c>h1</c> and any configured secret
/// is enough (secret rotation).
/// </para>
/// <para>
/// The signature is checked first; then the timestamp must be within
/// <see cref="PaddleOptions.WebhookTolerance"/> of the clock (<see cref="TimeProvider"/>). Paddle does
/// not guarantee the order of delivery and can send an event more than once: deduplicate with
/// <see cref="PaddleEvent.EventId"/> and compare <see cref="PaddleEvent.OccurredAt"/>.
/// </para>
/// <para>A Paddle webhook has no live flag, so this class cannot check the environment. The secret of the destination ties the delivery to one environment.</para>
/// </remarks>
public sealed class PaddleWebhookVerifier
{
    internal const int MaxBodyLength = 1024 * 1024;

    // 9999-12-31T23:59:59Z, the last second that DateTimeOffset can hold.
    private const long MaxUnixSeconds = 253402300799;

    private static readonly byte[] colon = [(byte)':'];

    private readonly byte[][] secrets;
    private readonly TimeSpan tolerance;
    private readonly TimeProvider timeProvider;
    private readonly ILogger logger;

    /// <summary>Creates the verifier.</summary>
    /// <param name="options">The Paddle options (<see cref="PaddleOptions.WebhookSecrets"/> and <see cref="PaddleOptions.WebhookTolerance"/> are used).</param>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="logger">The logger.</param>
    /// <exception cref="StoreConfigurationException">A secret or the tolerance is not valid.</exception>
    public PaddleWebhookVerifier(IOptions<PaddleOptions> options, TimeProvider timeProvider, ILogger<PaddleWebhookVerifier> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        var value = options.Value;
        if (value.WebhookSecrets.Count == 0 || value.WebhookSecrets.Any(s => !IsWebhookSecret(s)))
        {
            throw new StoreConfigurationException("PaddleOptions.WebhookSecrets must have at least one secret, and each must start with pdl_ntfset_.");
        }

        if (value.WebhookTolerance <= TimeSpan.Zero || value.WebhookTolerance > MaxTolerance)
        {
            throw new StoreConfigurationException("PaddleOptions.WebhookTolerance must be more than 0 and at most 1 hour.");
        }

        secrets = value.WebhookSecrets.Select(Encoding.UTF8.GetBytes).ToArray();
        tolerance = value.WebhookTolerance;
        this.timeProvider = timeProvider;
        this.logger = logger;
    }

    internal static TimeSpan MaxTolerance { get; } = TimeSpan.FromHours(1);

    /// <summary>Verifies the signature and the timestamp and reads the envelope.</summary>
    /// <param name="body">The raw request body, as received.</param>
    /// <param name="signatureHeader">The <c>Paddle-Signature</c> header value.</param>
    /// <returns>The verified envelope.</returns>
    /// <exception cref="SignatureVerificationException">
    /// The header or the body is malformed (<see cref="VerificationFailure.MalformedData"/>), no signature matches
    /// (<see cref="VerificationFailure.InvalidSignature"/>) or the timestamp is outside the window
    /// (<see cref="VerificationFailure.TimestampOutOfTolerance"/>).
    /// </exception>
    public PaddleEvent Verify(ReadOnlySpan<byte> body, string? signatureHeader)
    {
        try
        {
            return VerifyCore(body, signatureHeader);
        }
        catch (SignatureVerificationException e)
        {
            PaddleLog.WebhookRejected(logger, e.Failure);
            throw;
        }
    }

    internal static bool IsWebhookSecret(string? secret) =>
        secret is not null && secret.Length > "pdl_ntfset_".Length && secret.StartsWith("pdl_ntfset_", StringComparison.Ordinal) && !secret.Any(char.IsWhiteSpace);

    private PaddleEvent VerifyCore(ReadOnlySpan<byte> body, string? signatureHeader)
    {
        if (body.Length > MaxBodyLength)
        {
            throw Failure(VerificationFailure.MalformedData, "The webhook body is larger than 1 MiB.");
        }

        var header = PaddleSignatureHeader.Parse(signatureHeader)
            ?? throw Failure(VerificationFailure.MalformedData, "The Paddle-Signature header is missing or has no single ts and no valid h1 signature.");

        if (!SignatureMatches(header, body))
        {
            throw Failure(VerificationFailure.InvalidSignature, "No h1 signature matches a configured webhook secret.");
        }

        // The signature is valid: now the replay window. A bad signature never reveals the timing rule.
        var now = timeProvider.GetUtcNow();
        if (header.Timestamp > MaxUnixSeconds
            || (now - DateTimeOffset.FromUnixTimeSeconds(header.Timestamp)).Duration() > tolerance)
        {
            throw Failure(VerificationFailure.TimestampOutOfTolerance, "The signed timestamp is outside the accepted time window.");
        }

        return ReadEvent(body);
    }

    private bool SignatureMatches(PaddleSignatureHeader header, ReadOnlySpan<byte> body)
    {
        // The signed text uses the parsed number in canonical form, as Stripe does. A validly signed header
        // with a leading zero in ts would not verify; Paddle does not send one.
        Span<byte> timestamp = stackalloc byte[20];
        header.Timestamp.TryFormat(timestamp, out var written, provider: CultureInfo.InvariantCulture);
        Span<byte> expected = stackalloc byte[HMACSHA256.HashSizeInBytes];
        var match = false;
        foreach (var secret in secrets)
        {
            using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, secret);
            hmac.AppendData(timestamp[..written]);
            hmac.AppendData(colon);
            hmac.AppendData(body);
            hmac.GetHashAndReset(expected);
            foreach (var signature in header.Signatures)
            {
                // No early exit: every pair is compared.
                match |= CryptographicOperations.FixedTimeEquals(expected, signature);
            }
        }

        return match;
    }

    private static PaddleEvent ReadEvent(ReadOnlySpan<byte> body)
    {
        PaddleEventEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize(body, PaddleJsonContext.Default.PaddleEventEnvelope);
        }
        catch (JsonException e)
        {
            throw Failure(VerificationFailure.MalformedData, "The webhook body is not a valid Paddle event.", e);
        }

        if (envelope is not { OccurredAt: { } occurredAt, Data: { ValueKind: JsonValueKind.Object } data }
            || !PaddleIds.IsValid(envelope.EventId)
            || string.IsNullOrEmpty(envelope.EventType))
        {
            throw Failure(VerificationFailure.MalformedData, "The Paddle event has no valid event_id, event_type, occurred_at or data.");
        }

        return new PaddleEvent
        {
            EventId = envelope.EventId!,
            EventType = envelope.EventType,
            OccurredAt = occurredAt,
            NotificationId = PaddleIds.IsValid(envelope.NotificationId) ? envelope.NotificationId : null,
            Data = ReadData(data),
        };
    }

    // The event is signed and the envelope is valid: the shape of data never fails it.
    private static PaddleEventData ReadData(JsonElement data)
    {
        string? scheduled = null;
        if (data.TryGetProperty("scheduled_change", out var change) && change.ValueKind == JsonValueKind.Object)
        {
            scheduled = String(change, "action");
        }

        return new PaddleEventData
        {
            Id = Id(data, "id"),
            Status = String(data, "status"),
            Origin = String(data, "origin"),
            Action = String(data, "action"),
            AdjustmentType = String(data, "type"),
            ScheduledChangeAction = scheduled,
            HasTrial = HasTrial(data),
            SubscriptionId = Id(data, "subscription_id"),
            TransactionId = Id(data, "transaction_id"),
        };
    }

    private static bool HasTrial(JsonElement data)
    {
        if (data.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
            && items.EnumerateArray().Any(i => i.ValueKind == JsonValueKind.Object
                && i.TryGetProperty("trial_dates", out var dates) && dates.ValueKind == JsonValueKind.Object))
        {
            return true;
        }

        // started_at is the start of the trial; first_billed_at is the first charge (documented to differ after a trial).
        return Time(data, "started_at") is { } started && Time(data, "first_billed_at") is { } billed
            && billed - started >= TimeSpan.FromHours(1);
    }

    private static DateTimeOffset? Time(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        && value.TryGetDateTimeOffset(out var time) ? time : null;

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Id(JsonElement element, string name) =>
        String(element, name) is { } id && PaddleIds.IsValid(id) ? id : null;

    private static SignatureVerificationException Failure(VerificationFailure failure, string message, Exception? inner = null) =>
        new(failure, message, inner);
}
