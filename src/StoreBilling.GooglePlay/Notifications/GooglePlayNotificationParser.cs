using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.GooglePlay.Logging;
using StoreBilling.GooglePlay.Serialization;

namespace StoreBilling.GooglePlay;

/// <summary>
/// Verifies and parses Google Play Real-time Developer Notifications from Pub/Sub push requests and
/// pull messages.
/// </summary>
/// <remarks>
/// <para>
/// The notification must have exactly one block and the package name of the options. With
/// <see cref="GooglePlayOptions.ResolveState"/> (default) the parser reads the current state of the
/// purchase from the Google Play Developer API. A transient API error propagates, so the host answers
/// with a non-2xx status and Pub/Sub sends the message again. A non-transient error for a voided
/// purchase (for example 410 for a token that is too old) returns the notification without a
/// snapshot: the refund is still in <see cref="GooglePlayNotification.Payload"/>.
/// </para>
/// <para>Deduplicate on <see cref="StoreNotification.NotificationId"/>: Pub/Sub can send a message more than once.</para>
/// </remarks>
public sealed class GooglePlayNotificationParser : IGooglePlayNotificationParser
{
    /// <summary>The largest accepted body or message data, in bytes.</summary>
    internal const int MaxBodyLength = 64 * 1024;

    private const int SubscriptionProduct = 1;
    private const int OneTimeProduct = 2;
    private const int Revoked = 12;
    private const int FullRefund = 1;

    // 9999-12-31T23:59:59.999Z, the last millisecond that DateTimeOffset can hold.
    private const long MaxEventTimeMillis = 253402300799999;

    private readonly PushTokenVerifier pushTokenVerifier;
    private readonly PlayDeveloperApiClient client;
    private readonly GooglePlayOptions options;
    private readonly ILogger logger;

    /// <summary>Creates the parser.</summary>
    /// <param name="pushTokenVerifier">Verifies the push token.</param>
    /// <param name="client">Reads the purchase state when <see cref="GooglePlayOptions.ResolveState"/> is <see langword="true"/>.</param>
    /// <param name="options">The Google Play options.</param>
    /// <param name="logger">The logger.</param>
    public GooglePlayNotificationParser(
        PushTokenVerifier pushTokenVerifier,
        PlayDeveloperApiClient client,
        IOptions<GooglePlayOptions> options,
        ILogger<GooglePlayNotificationParser> logger)
    {
        ArgumentNullException.ThrowIfNull(pushTokenVerifier);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        this.pushTokenVerifier = pushTokenVerifier;
        this.client = client;
        this.options = options.Value;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task<GooglePlayNotification> ParsePushAsync(ReadOnlyMemory<byte> body, string? authorizationHeader, CancellationToken ct = default)
    {
        await pushTokenVerifier.VerifyAsync(authorizationHeader, ct).ConfigureAwait(false);
        if (body.Length > MaxBodyLength)
        {
            throw Malformed("The push body is larger than 64 KiB.");
        }

        Models.PubSubPushEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize(body.Span, GooglePlayJsonContext.Default.PubSubPushEnvelope);
        }
        catch (JsonException e)
        {
            throw Malformed("The push body is not valid JSON.", e);
        }

        var message = envelope?.Message;
        var messageId = NonEmpty(message?.MessageId) ?? NonEmpty(message?.MessageIdSnakeCase);
        var publishTimeText = NonEmpty(message?.PublishTime) ?? NonEmpty(message?.PublishTimeSnakeCase);
        if (message?.Data is not { Length: > 0 } dataText || messageId is null || publishTimeText is null)
        {
            throw Malformed("The push body has no message data, message ID or publish time.");
        }

        if (!GoogleTime.TryParse(publishTimeText, out var publishTime))
        {
            throw Malformed("The publish time of the push message is not valid.");
        }

        var data = new byte[(dataText.Length * 3 / 4) + 3];
        if (!Convert.TryFromBase64String(dataText, data, out var written))
        {
            throw Malformed("The push message data is not valid base64.");
        }

        return await ParseMessageAsync(messageId, data.AsMemory(0, written), publishTime, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<GooglePlayNotification> ParseMessageAsync(string messageId, ReadOnlyMemory<byte> data, DateTimeOffset publishTime, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(messageId);
        if (data.Length > MaxBodyLength)
        {
            throw Malformed("The message data is larger than 64 KiB.");
        }

        DeveloperNotification? payload;
        try
        {
            payload = JsonSerializer.Deserialize(data.Span, GooglePlayJsonContext.Default.DeveloperNotification);
        }
        catch (JsonException e)
        {
            throw Malformed("The message data is not a valid developer notification.", e);
        }

        if (payload is null)
        {
            throw Malformed("The message data is not a valid developer notification.");
        }

        if (BlockCount(payload) > 1)
        {
            throw Malformed("The developer notification has more than one notification block.");
        }

        if (!string.Equals(payload.PackageName, options.PackageName, StringComparison.Ordinal))
        {
            throw new SignatureVerificationException(
                VerificationFailure.AppIdentityMismatch, "The developer notification is not for the configured package name.");
        }

        if (payload.EventTimeMillis is not { } eventTime || eventTime is < 0 or > MaxEventTimeMillis)
        {
            throw Malformed("The developer notification has no valid event time.");
        }

        var kind = GooglePlayMapper.ToNotificationKind(payload);
        var (rawType, rawSubtype) = GooglePlayMapper.ToRawType(payload);
        var token = payload.SubscriptionNotification?.PurchaseToken
            ?? payload.OneTimeProductNotification?.PurchaseToken
            ?? payload.VoidedPurchaseNotification?.PurchaseToken;
        var (subscription, purchase) = options.ResolveState && !string.IsNullOrEmpty(token)
            ? await ResolveAsync(payload, token, ct).ConfigureAwait(false)
            : (null, null);

        var environment = subscription?.Environment ?? purchase?.Environment;
        if (environment is { } resolved && !options.AcceptedEnvironments.Includes(resolved))
        {
            throw new SignatureVerificationException(
                VerificationFailure.EnvironmentNotAccepted, $"The {resolved} environment is not accepted.");
        }

        GooglePlayLog.NotificationParsed(logger, rawType, rawSubtype, kind);
        return new GooglePlayNotification
        {
            Store = Store.GooglePlay,
            NotificationId = messageId,
            Kind = kind,
            RawType = rawType,
            RawSubtype = rawSubtype,
            SentAt = DateTimeOffset.FromUnixTimeMilliseconds(eventTime),
            Environment = environment,
            PackageName = payload.PackageName!,
            PurchaseToken = token,
            ProductId = payload.OneTimeProductNotification?.Sku
                ?? (subscription?.ProductIds is { Count: > 0 } productIds ? productIds[0] : null)
                ?? (purchase?.LineItems is { Count: > 0 } lineItems ? lineItems[0].ProductId : null),
            Payload = payload,
            PublishTime = publishTime,
            Subscription = subscription,
            Purchase = purchase,
        };
    }

    private async Task<(SubscriptionSnapshot? Subscription, PurchaseSnapshot? Purchase)> ResolveAsync(
        DeveloperNotification payload, string token, CancellationToken ct)
    {
        if (payload.SubscriptionNotification is { } notification)
        {
            var snapshot = await GetSubscriptionAsync(token, ct).ConfigureAwait(false);
            if (notification.NotificationType == Revoked && snapshot.Snapshot.Status == SubscriptionStatus.Expired)
            {
                return (Revoke(snapshot, SubscriptionStatus.Revoked), null);
            }

            return (snapshot.Snapshot, null);
        }

        if (payload.OneTimeProductNotification is not null)
        {
            return (null, await GetPurchaseAsync(token, ct).ConfigureAwait(false));
        }

        if (payload.VoidedPurchaseNotification is { } voided)
        {
            try
            {
                switch (voided.ProductType)
                {
                    case SubscriptionProduct:
                        // A voided order can be one renewal that was refunded while the subscription
                        // stays live; only a subscription that Google ended is marked refunded.
                        var snapshot = await GetSubscriptionAsync(token, ct).ConfigureAwait(false);
                        return (voided.RefundType == FullRefund && snapshot.Snapshot.Status == SubscriptionStatus.Expired
                            ? Revoke(snapshot, SubscriptionStatus.Refunded)
                            : snapshot.Snapshot, null);
                    case OneTimeProduct:
                        return (null, await GetPurchaseAsync(token, ct).ConfigureAwait(false));
                }
            }
            catch (StoreApiException e) when (!e.IsTransient)
            {
                GooglePlayLog.VoidedStateUnavailable(logger, e.StatusCode);
            }
        }

        return (null, null);
    }

    private static SubscriptionSnapshot Revoke((SubscriptionSnapshot Snapshot, SubscriptionPurchaseV2 Raw) subscription, SubscriptionStatus status) =>
        subscription.Snapshot with { Status = status, RevocationReason = GooglePlayMapper.ToRevocationReason(subscription.Raw) };

    private async Task<(SubscriptionSnapshot Snapshot, SubscriptionPurchaseV2 Raw)> GetSubscriptionAsync(string token, CancellationToken ct)
    {
        var observedAt = client.TimeProvider.GetUtcNow();
        var raw = await client.GetSubscriptionAsync(token, ct).ConfigureAwait(false);
        return (GooglePlayMapper.ToSubscriptionSnapshot(token, raw) with { ObservedAt = observedAt }, raw);
    }

    private async Task<PurchaseSnapshot> GetPurchaseAsync(string token, CancellationToken ct)
    {
        var observedAt = client.TimeProvider.GetUtcNow();
        var raw = await client.GetProductPurchaseAsync(token, ct).ConfigureAwait(false);
        return GooglePlayMapper.ToPurchaseSnapshot(token, raw) with { ObservedAt = observedAt };
    }

    private static int BlockCount(DeveloperNotification payload) =>
        (payload.SubscriptionNotification is null ? 0 : 1)
        + (payload.OneTimeProductNotification is null ? 0 : 1)
        + (payload.VoidedPurchaseNotification is null ? 0 : 1)
        + (payload.PendingRefundReviewNotification is null ? 0 : 1)
        + (payload.TestNotification is null ? 0 : 1);

    private static string? NonEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static SignatureVerificationException Malformed(string message, Exception? inner = null) =>
        new(VerificationFailure.MalformedData, message, inner);
}
