using Microsoft.Extensions.Logging;

namespace StoreBilling.AppStore.Logging;

/// <summary>Log messages of the App Store package. They never contain tokens, payloads or keys.</summary>
internal static partial class AppStoreLog
{
    [LoggerMessage(EventId = 1001, Level = LogLevel.Information,
        Message = "App Store signed data rejected: {Failure} ({DataKind})")]
    public static partial void SignedDataRejected(ILogger logger, VerificationFailure failure, string dataKind);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Warning,
        Message = "App Store certificate revocation check did not complete ({DataKind})")]
    public static partial void RevocationCheckIncomplete(ILogger logger, string dataKind);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Debug,
        Message = "App Store certificate chain found in the revocation check cache")]
    public static partial void ChainCacheHit(ILogger logger);

    [LoggerMessage(EventId = 2001, Level = LogLevel.Information,
        Message = "App Store Server API {Endpoint} ({Environment}) returned {StatusCode} in {DurationMs} ms")]
    public static partial void ApiCallCompleted(ILogger logger, string endpoint, StoreEnvironment environment, int statusCode, long durationMs);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Warning,
        Message = "App Store Server API {Endpoint} ({Environment}) failed: {Reason} after {DurationMs} ms")]
    public static partial void ApiCallFailed(ILogger logger, string endpoint, StoreEnvironment environment, string reason, long durationMs);

    [LoggerMessage(EventId = 3001, Level = LogLevel.Debug,
        Message = "App Store transaction not found in Production; trying Sandbox")]
    public static partial void SandboxFallback(ILogger logger);

    [LoggerMessage(EventId = 4001, Level = LogLevel.Information,
        Message = "App Store notification parsed: {NotificationType} {Subtype} ({Environment})")]
    public static partial void NotificationParsed(ILogger logger, string notificationType, string? subtype, StoreEnvironment? environment);
}
