using System.Text.Json;
using StoreBilling.AppStore.Serialization;

namespace StoreBilling.AppStore.Verification;

/// <summary>Which app identity checks apply to a payload.</summary>
internal enum IdentityCheck
{
    /// <summary>Renewal info: no bundle ID in the payload; environment only.</summary>
    None,

    /// <summary>Transaction: bundle ID (signed transactions carry no app Apple ID).</summary>
    BundleId,

    /// <summary>Notification block: bundle ID, and the app Apple ID in Production.</summary>
    BundleIdAndProductionAppAppleId,

    /// <summary>Notification without any identifying block: always rejected.</summary>
    NoBlock,
}

/// <summary>The fields of a payload that bind it to an app, an environment and a time.</summary>
internal sealed record Identity(
    long? SignedDate,
    string? Environment,
    IdentityCheck Check,
    string? BundleId,
    long? AppAppleId);

/// <summary>Reads the identity of a notification from whichever block it has.</summary>
internal static class NotificationIdentity
{
    private const string SandboxPrefix = "SANDBOX";

    /// <summary>
    /// Field names confirmed against the Apple reference: <c>data</c>, <c>summary</c>,
    /// <c>appData</c> and <c>unclaimInfo</c> have <c>appAppleId</c>, <c>bundleId</c> and
    /// <c>environment</c>. <c>externalPurchaseToken</c> has <c>appAppleId</c> and <c>bundleId</c>
    /// but no <c>environment</c>; as in Apple's App Store Server Libraries, an
    /// <c>externalPurchaseId</c> that starts with <c>SANDBOX</c> means Sandbox, else Production.
    /// </summary>
    public static Identity From(NotificationPayload payload)
    {
        if (string.IsNullOrEmpty(payload.NotificationType) || string.IsNullOrEmpty(payload.NotificationUuid))
        {
            throw new SignatureVerificationException(
                VerificationFailure.MalformedData, "The notification has no notificationType or notificationUUID.");
        }

        var summary = Present(payload.Summary);
        var appData = Present(payload.AppData);
        var externalPurchaseToken = Present(payload.ExternalPurchaseToken);
        var unclaimInfo = Present(payload.UnclaimInfo);
        var blocks = (payload.Data is null ? 0 : 1)
            + (summary is null ? 0 : 1)
            + (appData is null ? 0 : 1)
            + (externalPurchaseToken is null ? 0 : 1)
            + (unclaimInfo is null ? 0 : 1);
        if (blocks > 1)
        {
            throw new SignatureVerificationException(
                VerificationFailure.MalformedData, "The notification has more than one data block.");
        }

        if (payload.Data is { } data)
        {
            return Block(payload, data.Environment, data.BundleId, data.AppAppleId);
        }

        if (externalPurchaseToken is { } token)
        {
            var identity = Read(token);
            var environment = identity.ExternalPurchaseId?.StartsWith(SandboxPrefix, StringComparison.Ordinal) == true
                ? "Sandbox"
                : "Production";
            return Block(payload, environment, identity.BundleId, identity.AppAppleId);
        }

        if ((summary ?? appData ?? unclaimInfo) is { } element)
        {
            var identity = Read(element);
            return Block(payload, identity.Environment, identity.BundleId, identity.AppAppleId);
        }

        return new Identity(payload.SignedDate, null, IdentityCheck.NoBlock, null, null);
    }

    private static Identity Block(NotificationPayload payload, string? environment, string? bundleId, long? appAppleId) =>
        new(payload.SignedDate, environment, IdentityCheck.BundleIdAndProductionAppAppleId, bundleId, appAppleId);

    private static JsonElement? Present(JsonElement? element) =>
        element is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined } ? element : null;

    private static NotificationBlockIdentity Read(JsonElement element)
    {
        try
        {
            return element.Deserialize(AppStoreJsonContext.Default.NotificationBlockIdentity)
                ?? throw new SignatureVerificationException(VerificationFailure.MalformedData, "A notification block is empty.");
        }
        catch (JsonException e)
        {
            throw new SignatureVerificationException(VerificationFailure.MalformedData, "A notification block is not valid.", e);
        }
    }
}
