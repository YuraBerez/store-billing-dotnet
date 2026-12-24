using Microsoft.Extensions.Logging;

namespace StoreBilling.Paddle.Logging;

/// <summary>Log messages of the Paddle package. They never contain keys, secrets, the signature header, URIs, bodies or custom data.</summary>
internal static partial class PaddleLog
{
    [LoggerMessage(EventId = 1001, Level = LogLevel.Information,
        Message = "Paddle webhook rejected: {Failure}")]
    public static partial void WebhookRejected(ILogger logger, VerificationFailure failure);

    [LoggerMessage(EventId = 4001, Level = LogLevel.Information,
        Message = "Paddle notification parsed: {RawType} ({Kind})")]
    public static partial void NotificationParsed(ILogger logger, string rawType, NotificationKind kind);
}
