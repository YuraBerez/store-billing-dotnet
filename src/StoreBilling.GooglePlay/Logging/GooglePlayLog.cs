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
}
