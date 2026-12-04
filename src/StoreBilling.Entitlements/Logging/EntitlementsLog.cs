using Microsoft.Extensions.Logging;

namespace StoreBilling.Entitlements;

/// <summary>
/// Log messages of the entitlements package (event IDs 6001–6011). They never contain a token,
/// an account token or a subject identifier.
/// </summary>
internal static partial class EntitlementsLog
{
    [LoggerMessage(EventId = 6005, Level = LogLevel.Debug,
        Message = "Entitlement catalog version {Version} loaded")]
    public static partial void CatalogLoaded(ILogger logger, string version);

    [LoggerMessage(EventId = 6006, Level = LogLevel.Information,
        Message = "Manual grant {GrantId} of entitlement {EntitlementKey} created")]
    public static partial void ManualGrantCreated(ILogger logger, Guid grantId, string entitlementKey);

    [LoggerMessage(EventId = 6007, Level = LogLevel.Information,
        Message = "Manual grant {GrantId} revoked")]
    public static partial void ManualGrantRevoked(ILogger logger, Guid grantId);
}
