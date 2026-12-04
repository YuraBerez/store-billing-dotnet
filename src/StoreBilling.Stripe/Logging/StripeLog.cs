using Microsoft.Extensions.Logging;

namespace StoreBilling.Stripe.Logging;

/// <summary>Log messages of the Stripe package. They never contain keys, secrets, the signature header, bodies, metadata or customer data.</summary>
internal static partial class StripeLog
{
    [LoggerMessage(EventId = 1001, Level = LogLevel.Information,
        Message = "Stripe webhook rejected: {Failure}")]
    public static partial void WebhookRejected(ILogger logger, VerificationFailure failure);

    [LoggerMessage(EventId = 4001, Level = LogLevel.Information,
        Message = "Stripe notification parsed: {RawType} ({Kind})")]
    public static partial void NotificationParsed(ILogger logger, string rawType, NotificationKind kind);
}
