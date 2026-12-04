using Microsoft.Extensions.Logging;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>Log messages of the EF Core store (event ID 6011 of the entitlements range).</summary>
internal static class EntitlementsEfLog
{
    private static readonly Action<ILogger, string, Exception?> StoredCatalogDiffers = LoggerMessage.Define<string>(
        LogLevel.Warning,
        new EventId(6011, nameof(CatalogDiffersFromSeed)),
        "The stored entitlement catalog (version {Version}) differs from the in-code catalog; the stored catalog is used");

    public static void CatalogDiffersFromSeed(ILogger logger, string version) => StoredCatalogDiffers(logger, version, null);
}
