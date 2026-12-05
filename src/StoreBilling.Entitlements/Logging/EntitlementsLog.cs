using Microsoft.Extensions.Logging;

namespace StoreBilling.Entitlements;

/// <summary>
/// Log messages of the entitlements package (event IDs 6001–6011). They never contain a token,
/// an account token or a subject identifier.
/// </summary>
internal static partial class EntitlementsLog
{
    [LoggerMessage(EventId = 6001, Level = LogLevel.Warning,
        Message = "{Store} {Environment} snapshot not applied: {Outcome}")]
    public static partial void SnapshotNotApplied(ILogger logger, Store store, StoreEnvironment environment, ApplyOutcome outcome);

    [LoggerMessage(EventId = 6002, Level = LogLevel.Information,
        Message = "{Store} {Environment} grant superseded by a paid replacement")]
    public static partial void LinkedGrantSuperseded(ILogger logger, Store store, StoreEnvironment environment);

    [LoggerMessage(EventId = 6003, Level = LogLevel.Warning,
        Message = "{Store} {Environment} snapshot that removes access stored with binding issue {Issue}")]
    public static partial void RemovalStoredWithBindingIssue(ILogger logger, Store store, StoreEnvironment environment, ApplyOutcome issue);

    [LoggerMessage(EventId = 6004, Level = LogLevel.Debug,
        Message = "{Store} snapshot has no ObservedAt; the apply time is used")]
    public static partial void ObservedAtMissing(ILogger logger, Store store);

    [LoggerMessage(EventId = 6005, Level = LogLevel.Debug,
        Message = "Entitlement catalog version {Version} loaded")]
    public static partial void CatalogLoaded(ILogger logger, string version);

    [LoggerMessage(EventId = 6006, Level = LogLevel.Information,
        Message = "Manual grant {GrantId} of entitlement {EntitlementKey} created")]
    public static partial void ManualGrantCreated(ILogger logger, Guid grantId, string entitlementKey);

    [LoggerMessage(EventId = 6007, Level = LogLevel.Information,
        Message = "Manual grant {GrantId} revoked")]
    public static partial void ManualGrantRevoked(ILogger logger, Guid grantId);

    [LoggerMessage(EventId = 6008, Level = LogLevel.Warning,
        Message = "{Store} {Environment} linked grant of another subject not superseded")]
    public static partial void LinkedGrantOfOtherSubject(ILogger logger, Store store, StoreEnvironment environment);
}
