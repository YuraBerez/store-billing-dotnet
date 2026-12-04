using Microsoft.Extensions.Logging;

namespace StoreBilling.Stripe.Logging;

/// <summary>Log messages of the Stripe package. They never contain keys, secrets, the signature header, URIs, bodies, metadata or customer data.</summary>
internal static partial class StripeLog
{
    [LoggerMessage(EventId = 1001, Level = LogLevel.Information,
        Message = "Stripe webhook rejected: {Failure}")]
    public static partial void WebhookRejected(ILogger logger, VerificationFailure failure);

    [LoggerMessage(EventId = 2001, Level = LogLevel.Information,
        Message = "Stripe API {Operation} returned {StatusCode} in {DurationMs} ms (request {RequestId})")]
    public static partial void ApiCallCompleted(ILogger logger, string operation, int statusCode, long durationMs, string? requestId);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Warning,
        Message = "Stripe API {Operation} failed: {Reason} after {DurationMs} ms")]
    public static partial void ApiCallFailed(ILogger logger, string operation, string reason, long durationMs);

    [LoggerMessage(EventId = 3001, Level = LogLevel.Warning,
        Message = "Stripe account token in metadata differs from client_reference_id; the metadata token is used")]
    public static partial void AccountTokenConflict(ILogger logger);

    [LoggerMessage(EventId = 3002, Level = LogLevel.Debug,
        Message = "Stripe account token read from the Checkout session")]
    public static partial void AccountTokenFromSession(ILogger logger);

    [LoggerMessage(EventId = 4001, Level = LogLevel.Information,
        Message = "Stripe notification parsed: {RawType} ({Kind})")]
    public static partial void NotificationParsed(ILogger logger, string rawType, NotificationKind kind);

    [LoggerMessage(EventId = 4002, Level = LogLevel.Warning,
        Message = "Stripe notification subscription could not be resolved ({Reason}); no subscription snapshot")]
    public static partial void StateUnavailable(ILogger logger, string reason);
}
