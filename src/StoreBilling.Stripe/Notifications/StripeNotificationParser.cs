using Microsoft.Extensions.Logging;
using StoreBilling.Stripe.Logging;

namespace StoreBilling.Stripe;

/// <summary>Verifies Stripe webhook events and maps the event type to a <see cref="NotificationKind"/>.</summary>
/// <remarks>Deduplicate on <see cref="StoreNotification.NotificationId"/>: Stripe can send an event more than once.</remarks>
public sealed class StripeNotificationParser : IStripeNotificationParser
{
    private readonly StripeWebhookVerifier verifier;
    private readonly ILogger logger;

    /// <summary>Creates the parser.</summary>
    /// <param name="verifier">Verifies the webhook signature.</param>
    /// <param name="logger">The logger.</param>
    public StripeNotificationParser(StripeWebhookVerifier verifier, ILogger<StripeNotificationParser> logger)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(logger);

        this.verifier = verifier;
        this.logger = logger;
    }

    /// <inheritdoc />
    public StripeNotification Parse(ReadOnlyMemory<byte> body, string? signatureHeader)
    {
        var stripeEvent = verifier.Verify(body.Span, signatureHeader);
        var data = stripeEvent.DataObject;
        var notification = new StripeNotification
        {
            Store = Store.Stripe,
            NotificationId = stripeEvent.Id,
            Kind = data.Id is null ? NotificationKind.Unknown : StripeKinds.Of(stripeEvent),
            RawType = stripeEvent.Type,
            SentAt = stripeEvent.Created,
            Environment = stripeEvent.Livemode ? StoreEnvironment.Production : StoreEnvironment.Sandbox,
            ObjectType = data.ObjectType,
            ObjectId = data.Id,
            ApiVersion = stripeEvent.ApiVersion,
            SubscriptionId = data.ObjectType == "subscription" && data.Id is not null ? data.Id : data.SubscriptionId,
            PaymentIntentId = data.ObjectType == "payment_intent" && data.Id is not null ? data.Id : data.PaymentIntentId,
        };
        StripeLog.NotificationParsed(logger, notification.RawType, notification.Kind);
        return notification;
    }
}
