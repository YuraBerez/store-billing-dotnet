using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.Stripe.Logging;
using StoreBilling.Stripe.Serialization;
using StoreBilling.Stripe.Verification;

namespace StoreBilling.Stripe;

/// <summary>
/// Verifies a Stripe webhook request: the <c>Stripe-Signature</c> header (HMAC-SHA256 over
/// <c>{t}.{raw body}</c> with each secret in <see cref="StripeOptions.WebhookSecrets"/>, any matching
/// <c>v1</c>, constant-time compare), then the timestamp window (<see cref="StripeOptions.WebhookTolerance"/>),
/// then the envelope, the mode of the key and that the event is not a Connect event.
/// </summary>
/// <remarks>
/// <para>
/// Pass the raw request body bytes, before any JSON binding: one changed byte fails the signature.
/// The timestamp is checked after the signature, so an unsigned request learns nothing about the window.
/// </para>
/// <para>
/// The signed timestamp limits a replay to the tolerance window. Deduplicate on the event ID: Stripe can
/// send an event more than once. The secrets, the header and the body are never logged and never put in
/// an exception message.
/// </para>
/// </remarks>
public sealed class StripeWebhookVerifier
{
    /// <summary>The largest accepted body, in bytes.</summary>
    internal const int MaxBodyLength = 1024 * 1024;

    // 9999-12-31T23:59:59Z, the last second that DateTimeOffset can hold.
    private const long MaxUnixSeconds = 253402300799;

    private static readonly byte[] dot = [(byte)'.'];

    private readonly byte[][] secrets;
    private readonly bool livemode;
    private readonly TimeSpan tolerance;
    private readonly TimeProvider timeProvider;
    private readonly ILogger logger;

    /// <summary>Creates the verifier.</summary>
    /// <param name="options">The Stripe options. <see cref="StripeOptions.SecretKey"/> and at least one webhook secret are required.</param>
    /// <param name="timeProvider">The clock for the timestamp window.</param>
    /// <param name="logger">The logger.</param>
    /// <exception cref="StoreConfigurationException">The key, the webhook secrets or the tolerance are not valid.</exception>
    public StripeWebhookVerifier(IOptions<StripeOptions> options, TimeProvider timeProvider, ILogger<StripeWebhookVerifier> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        var value = options.Value;
        livemode = KeyMode(value.SecretKey)
            ?? throw new StoreConfigurationException("StripeOptions.SecretKey must start with sk_live_, sk_test_, rk_live_ or rk_test_.");
        if (value.WebhookSecrets.Count == 0 || value.WebhookSecrets.Any(s => !IsWebhookSecret(s)))
        {
            throw new StoreConfigurationException("StripeOptions.WebhookSecrets must have at least one secret, and each must start with whsec_.");
        }

        if (value.WebhookTolerance <= TimeSpan.Zero || value.WebhookTolerance > MaxTolerance)
        {
            throw new StoreConfigurationException("StripeOptions.WebhookTolerance must be more than 0 and at most 1 hour.");
        }

        secrets = value.WebhookSecrets.Select(Encoding.UTF8.GetBytes).ToArray();
        tolerance = value.WebhookTolerance;
        this.timeProvider = timeProvider;
        this.logger = logger;
    }

    /// <summary>The largest accepted <see cref="StripeOptions.WebhookTolerance"/>.</summary>
    internal static TimeSpan MaxTolerance { get; } = TimeSpan.FromHours(1);

    /// <summary>Verifies the request and returns the event envelope.</summary>
    /// <param name="body">The raw request body bytes. At most 1 MiB.</param>
    /// <param name="signatureHeader">The value of the <c>Stripe-Signature</c> header, or <see langword="null"/>.</param>
    /// <returns>The verified event.</returns>
    /// <exception cref="SignatureVerificationException">
    /// <see cref="VerificationFailure.MalformedData"/> (header, size or envelope),
    /// <see cref="VerificationFailure.InvalidSignature"/>, <see cref="VerificationFailure.TimestampOutOfTolerance"/>,
    /// <see cref="VerificationFailure.EnvironmentNotAccepted"/> (the event mode is not the key mode) or
    /// <see cref="VerificationFailure.AppIdentityMismatch"/> (a Connect event). Answer with a 4xx status.
    /// The shape of <c>data.object</c> never fails a signed event: an ID that is missing or not a valid
    /// Stripe ID reads as <see langword="null"/>.
    /// </exception>
    public StripeEvent Verify(ReadOnlySpan<byte> body, string? signatureHeader)
    {
        try
        {
            return VerifyCore(body, signatureHeader);
        }
        catch (SignatureVerificationException e)
        {
            StripeLog.WebhookRejected(logger, e.Failure);
            throw;
        }
    }

    internal static bool? KeyMode(string? key) => key switch
    {
        null => null,
        _ when key.StartsWith("sk_live_", StringComparison.Ordinal) || key.StartsWith("rk_live_", StringComparison.Ordinal) => true,
        _ when key.StartsWith("sk_test_", StringComparison.Ordinal) || key.StartsWith("rk_test_", StringComparison.Ordinal) => false,
        _ => null,
    };

    internal static bool IsWebhookSecret(string? secret) =>
        secret is not null && secret.Length > "whsec_".Length && secret.StartsWith("whsec_", StringComparison.Ordinal) && !secret.Any(char.IsWhiteSpace);

    private StripeEvent VerifyCore(ReadOnlySpan<byte> body, string? signatureHeader)
    {
        if (body.Length > MaxBodyLength)
        {
            throw Failure(VerificationFailure.MalformedData, "The webhook body is larger than 1 MiB.");
        }

        var header = StripeSignatureHeader.Parse(signatureHeader)
            ?? throw Failure(VerificationFailure.MalformedData, "The Stripe-Signature header is missing or has no single timestamp and no valid v1 signature.");

        if (!SignatureMatches(header, body))
        {
            throw Failure(VerificationFailure.InvalidSignature, "No v1 signature matches a configured webhook secret.");
        }

        var now = timeProvider.GetUtcNow();
        if (header.Timestamp > MaxUnixSeconds
            || (now - DateTimeOffset.FromUnixTimeSeconds(header.Timestamp)).Duration() > tolerance)
        {
            throw Failure(VerificationFailure.TimestampOutOfTolerance, "The signed timestamp is outside the accepted time window.");
        }

        var stripeEvent = ReadEvent(body, out var account);
        if (stripeEvent.Livemode != livemode)
        {
            throw Failure(VerificationFailure.EnvironmentNotAccepted, livemode
                ? "A test mode event was sent to a live mode key."
                : "A live mode event was sent to a test mode key.");
        }

        if (account is not null)
        {
            throw Failure(VerificationFailure.AppIdentityMismatch, "Connect events (with an account) are not supported.");
        }

        return stripeEvent;
    }

    private bool SignatureMatches(StripeSignatureHeader header, ReadOnlySpan<byte> body)
    {
        Span<byte> timestamp = stackalloc byte[20];
        header.Timestamp.TryFormat(timestamp, out var written, provider: CultureInfo.InvariantCulture);
        Span<byte> expected = stackalloc byte[HMACSHA256.HashSizeInBytes];
        var match = false;
        foreach (var secret in secrets)
        {
            using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, secret);
            hmac.AppendData(timestamp[..written]);
            hmac.AppendData(dot);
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

    private static StripeEvent ReadEvent(ReadOnlySpan<byte> body, out string? account)
    {
        StripeEventEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize(body, StripeJsonContext.Default.StripeEventEnvelope);
        }
        catch (JsonException e)
        {
            throw Failure(VerificationFailure.MalformedData, "The webhook body is not a valid Stripe event.", e);
        }

        if (envelope is not { Created: { } created, Livemode: { } live, Data.Object: { ValueKind: JsonValueKind.Object } data }
            || !StripeIds.IsValid(envelope.Id)
            || string.IsNullOrEmpty(envelope.Type)
            || created is < 0 or > MaxUnixSeconds)
        {
            throw Failure(VerificationFailure.MalformedData, "The Stripe event has no valid id, type, created, livemode or data.object.");
        }

        account = envelope.Account;
        return new StripeEvent
        {
            Id = envelope.Id!,
            Type = envelope.Type,
            Created = DateTimeOffset.FromUnixTimeSeconds(created),
            Livemode = live,
            ApiVersion = envelope.ApiVersion,
            DataObject = ReadObject(data),
            PreviousAttributes = ReadPrevious(envelope.Data.PreviousAttributes, data),
        };
    }

    private static StripeEventObject ReadObject(JsonElement data)
    {
        // The event is signed and the envelope is valid: the object shape never fails it. Stripe sends
        // objects without an ID (for example the invoice of invoice.upcoming), so a missing or
        // badly shaped ID reads as null.
        var subscription = String(data, "subscription");
        if (subscription is null
            && data.TryGetProperty("parent", out var parent) && parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty("subscription_details", out var details) && details.ValueKind == JsonValueKind.Object)
        {
            subscription = String(details, "subscription");
        }

        long? cancelAt = data.TryGetProperty("cancel_at", out var c) && c.ValueKind == JsonValueKind.Number
            && c.TryGetInt64(out var seconds) && seconds is >= 0 and <= MaxUnixSeconds ? seconds : null;

        return new StripeEventObject
        {
            Id = Id(String(data, "id")),
            ObjectType = String(data, "object") is { Length: > 0 } objectType ? objectType : null,
            CustomerId = Id(String(data, "customer")),
            SubscriptionId = Id(subscription),
            PaymentIntentId = Id(String(data, "payment_intent")),
            Status = String(data, "status"),
            Mode = String(data, "mode"),
            PaymentStatus = String(data, "payment_status"),
            BillingReason = String(data, "billing_reason"),
            CancelAtPeriodEnd = data.TryGetProperty("cancel_at_period_end", out var b) && b.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? b.GetBoolean()
                : null,
            CancelAt = cancelAt is { } value ? DateTimeOffset.FromUnixTimeSeconds(value) : null,
        };
    }

    private static StripePreviousAttributes? ReadPrevious(JsonElement? previous, JsonElement data)
    {
        if (previous is not { ValueKind: JsonValueKind.Object } element)
        {
            return null;
        }

        return new StripePreviousAttributes
        {
            Keys = element.EnumerateObject().Select(p => p.Name).ToArray(),
            Status = String(element, "status"),
            PlanChanged = ItemPrices(element) is { } before && ItemPrices(data) is { } after && !before.SequenceEqual(after, StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// The sorted <c>price|quantity</c> pairs of <c>items.data[]</c>, or <see langword="null"/> when
    /// an item has no price or plan ID. Since API version <c>2025-03-31.basil</c> the period fields are
    /// on the items, so <c>items</c> changes on each renewal; only a price or quantity change is a plan change.
    /// </summary>
    private static string[]? ItemPrices(JsonElement owner)
    {
        if (!owner.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object
            || !items.TryGetProperty("data", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var pairs = new List<string>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || (RefId(item, "price") ?? RefId(item, "plan")) is not { } price)
            {
                return null;
            }

            var quantity = item.TryGetProperty("quantity", out var q) && q.ValueKind == JsonValueKind.Number && q.TryGetInt64(out var n) ? n : 1;
            pairs.Add(string.Create(CultureInfo.InvariantCulture, $"{price}|{quantity}"));
        }

        pairs.Sort(StringComparer.Ordinal);
        return [.. pairs];
    }

    /// <summary>A reference that is an ID string or an expanded object with an <c>id</c>.</summary>
    private static string? RefId(JsonElement owner, string name) =>
        !owner.TryGetProperty(name, out var value) ? null
        : value.ValueKind == JsonValueKind.Object ? String(value, "id")
        : value.ValueKind == JsonValueKind.String ? value.GetString()
        : null;

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Id(string? id) => StripeIds.IsValid(id) ? id : null;

    private static SignatureVerificationException Failure(VerificationFailure failure, string message, Exception? inner = null) =>
        new(failure, message, inner);
}
