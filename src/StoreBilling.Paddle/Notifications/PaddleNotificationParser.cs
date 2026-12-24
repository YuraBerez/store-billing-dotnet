using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.Paddle.Logging;

namespace StoreBilling.Paddle;

/// <summary>
/// Verifies Paddle webhooks and maps them to <see cref="PaddleNotification"/>. <see cref="Parse"/> makes no
/// network call.
/// </summary>
public sealed class PaddleNotificationParser : IPaddleNotificationParser
{
    private readonly PaddleWebhookVerifier webhookVerifier;
    private readonly StoreEnvironment environment;
    private readonly ILogger logger;

    /// <summary>Creates the parser.</summary>
    /// <param name="webhookVerifier">The webhook verifier.</param>
    /// <param name="options">The Paddle options (<see cref="PaddleOptions.Environment"/> is used).</param>
    /// <param name="logger">The logger.</param>
    public PaddleNotificationParser(PaddleWebhookVerifier webhookVerifier, IOptions<PaddleOptions> options, ILogger<PaddleNotificationParser> logger)
    {
        ArgumentNullException.ThrowIfNull(webhookVerifier);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        this.webhookVerifier = webhookVerifier;
        environment = options.Value.Environment
            ?? throw new StoreConfigurationException("PaddleOptions.Environment is required.");
        this.logger = logger;
    }

    /// <inheritdoc />
    public PaddleNotification Parse(ReadOnlyMemory<byte> body, string? signatureHeader)
    {
        var paddleEvent = webhookVerifier.Verify(body.Span, signatureHeader);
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
}
