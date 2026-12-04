using Microsoft.Extensions.Logging;

namespace StoreBilling.GooglePlay.Logging;

/// <summary>Log messages of the Google Play package. They never contain tokens, claims, payloads or keys.</summary>
internal static partial class GooglePlayLog
{
    [LoggerMessage(EventId = 1001, Level = LogLevel.Information,
        Message = "Google Play push token rejected: {Failure}")]
    public static partial void PushTokenRejected(ILogger logger, VerificationFailure failure);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Warning,
        Message = "Google signing keys could not be read: {Reason}")]
    public static partial void SigningKeysUnavailable(ILogger logger, string reason);

    [LoggerMessage(EventId = 2001, Level = LogLevel.Information,
        Message = "Google Play Developer API {Endpoint} returned {StatusCode} in {DurationMs} ms")]
    public static partial void ApiCallCompleted(ILogger logger, string endpoint, int statusCode, long durationMs);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Warning,
        Message = "Google Play Developer API {Endpoint} failed: {Reason} after {DurationMs} ms")]
    public static partial void ApiCallFailed(ILogger logger, string endpoint, string reason, long durationMs);

    [LoggerMessage(EventId = 2003, Level = LogLevel.Warning,
        Message = "Google OAuth access token request failed: {Reason}")]
    public static partial void AccessTokenFailed(ILogger logger, string reason);

    [LoggerMessage(EventId = 3001, Level = LogLevel.Debug,
        Message = "Google Play purchase is not a subscription (HTTP {StatusCode}); trying a one-time purchase")]
    public static partial void AcknowledgeProbeFallback(ILogger logger, int? statusCode);

    [LoggerMessage(EventId = 4001, Level = LogLevel.Information,
        Message = "Google Play notification parsed: {RawType} {RawSubtype} ({Kind})")]
    public static partial void NotificationParsed(ILogger logger, string rawType, string? rawSubtype, NotificationKind kind);

    [LoggerMessage(EventId = 4002, Level = LogLevel.Warning,
        Message = "Google Play voided purchase state could not be read (HTTP {StatusCode}); the notification has no snapshot")]
    public static partial void VoidedStateUnavailable(ILogger logger, int? statusCode);
}
