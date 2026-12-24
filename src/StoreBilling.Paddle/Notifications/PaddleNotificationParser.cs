using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.Paddle.Logging;

namespace StoreBilling.Paddle;

/// <summary>
/// Verifies Paddle webhooks and maps them to <see cref="PaddleNotification"/>. <see cref="Parse"/> makes no
/// network call; <see cref="GetEventAsync"/> and <see cref="ListEventsAsync"/> read the event stream.
/// </summary>
public sealed class PaddleNotificationParser : IPaddleNotificationParser
{
    private readonly PaddleWebhookVerifier webhookVerifier;
    private readonly PaddleApiClient client;
    private readonly PaddleVerifier verifier;
    private readonly StoreEnvironment environment;
    private readonly ILogger logger;

    /// <summary>Creates the parser.</summary>
    /// <param name="webhookVerifier">The webhook verifier.</param>
    /// <param name="client">The Paddle API client.</param>
    /// <param name="verifier">The verifier that reads the current state.</param>
    /// <param name="options">The Paddle options (<see cref="PaddleOptions.Environment"/> is used).</param>
    /// <param name="logger">The logger.</param>
    public PaddleNotificationParser(
        PaddleWebhookVerifier webhookVerifier,
        PaddleApiClient client,
        PaddleVerifier verifier,
        IOptions<PaddleOptions> options,
        ILogger<PaddleNotificationParser> logger)
    {
        ArgumentNullException.ThrowIfNull(webhookVerifier);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        this.webhookVerifier = webhookVerifier;
        this.client = client;
        this.verifier = verifier;
        environment = options.Value.Environment
            ?? throw new StoreConfigurationException("PaddleOptions.Environment is required.");
        this.logger = logger;
    }

    /// <inheritdoc />
    public PaddleNotification Parse(ReadOnlyMemory<byte> body, string? signatureHeader) =>
        FromEvent(webhookVerifier.Verify(body.Span, signatureHeader));

    /// <inheritdoc />
    public async Task<PaddleNotification?> GetEventAsync(string eventId, CancellationToken ct = default)
    {
        var paddleEvent = await client.FindEventAsync(eventId, ct).ConfigureAwait(false);
        if (paddleEvent is null)
        {
            PaddleLog.StateUnavailable(logger, "event not in the stream");
            return null;
        }

        return await ResolveAsync(FromEvent(paddleEvent), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<PaddleNotification> ListEventsAsync(
        DateTimeOffset since,
        IReadOnlyCollection<string>? types = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        string? after = null;
        while (true)
        {
            var page = await client.ListEventsAsync(since, types, after, ct).ConfigureAwait(false);
            var events = page.Data ?? [];
            foreach (var paddleEvent in events)
            {
                yield return FromEvent(paddleEvent);
            }

            if (!page.HasMore || events.Count == 0)
            {
                yield break;
            }

            after = events[^1].EventId;
        }
    }

    private PaddleNotification FromEvent(PaddleEvent paddleEvent)
    {
        var data = paddleEvent.Data;
        var entityType = paddleEvent.EventType.Split('.', 2)[0];
        var notification = new PaddleNotification
        {
            Store = Store.Paddle,
            NotificationId = paddleEvent.EventId,
            Kind = data.Id is null ? NotificationKind.Unknown : PaddleKinds.Of(paddleEvent),
            RawType = paddleEvent.EventType,
            RawSubtype = data.Action ?? data.Origin,
            Status = data.Status,
            AdjustmentType = data.AdjustmentType,
            ScheduledChangeAction = data.ScheduledChangeAction,
            SentAt = paddleEvent.OccurredAt,
            Environment = environment,
            EntityType = entityType,
            EntityId = data.Id,
            SubscriptionId = entityType == "subscription" && data.Id is not null ? data.Id : data.SubscriptionId,
            TransactionId = entityType == "transaction" && data.Id is not null ? data.Id : data.TransactionId,
        };
        PaddleLog.NotificationParsed(logger, notification.RawType, notification.Kind);
        return notification;
    }

    private async Task<PaddleNotification> ResolveAsync(PaddleNotification notification, CancellationToken ct)
    {
        try
        {
            if (notification.EntityType is not ("subscription" or "transaction" or "adjustment"))
            {
                return notification;
            }

            if (notification.SubscriptionId is { } subscriptionId)
            {
                return notification with { Subscription = await verifier.VerifySubscriptionAsync(Proof(subscriptionId), ct).ConfigureAwait(false) };
            }

            // A one-time transaction, or the transaction of an adjustment without a subscription.
            return notification.TransactionId is { } transactionId
                ? notification with { Purchase = await verifier.VerifyPurchaseAsync(Proof(transactionId), ct).ConfigureAwait(false) }
                : notification;
        }
        catch (StoreApiException e) when (e.StatusCode == 404)
        {
            PaddleLog.StateUnavailable(logger, "not found");
            return notification;
        }
        catch (SignatureVerificationException e)
        {
            // The entity is not what the event says (for example a transaction of a subscription): no state.
            PaddleLog.StateUnavailable(logger, e.Failure.ToString());
            return notification;
        }
    }

    private static PurchaseProof Proof(string token) => new(Store.Paddle, "", token);
}
