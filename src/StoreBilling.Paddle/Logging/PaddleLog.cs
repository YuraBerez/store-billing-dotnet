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

    [LoggerMessage(EventId = 2001, Level = LogLevel.Information,
        Message = "Paddle API {Operation} returned {StatusCode} in {DurationMs} ms (request {RequestId})")]
    public static partial void ApiCallCompleted(ILogger logger, string operation, int statusCode, long durationMs, string? requestId);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Warning,
        Message = "Paddle API {Operation} failed: {Reason} after {DurationMs} ms")]
    public static partial void ApiCallFailed(ILogger logger, string operation, string reason, long durationMs);

    [LoggerMessage(EventId = 3001, Level = LogLevel.Warning,
        Message = "Paddle account token in the subscription differs from the one in the transaction; no account token is returned")]
    public static partial void AccountTokenConflict(ILogger logger);

    [LoggerMessage(EventId = 3002, Level = LogLevel.Debug,
        Message = "Paddle transaction has an account token but the subscription has none; no account token is returned")]
    public static partial void AccountTokenOnTransactionOnly(ILogger logger);

    [LoggerMessage(EventId = 4002, Level = LogLevel.Warning,
        Message = "Paddle notification state could not be resolved ({Reason}); no snapshot")]
    public static partial void StateUnavailable(ILogger logger, string reason);
}
