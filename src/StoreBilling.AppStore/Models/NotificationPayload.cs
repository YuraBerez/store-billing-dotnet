using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoreBilling.AppStore;

/// <summary>
/// The decoded payload of an App Store Server Notification V2 (<c>responseBodyV2DecodedPayload</c>).
/// It has exactly one of <see cref="Data"/>, <see cref="Summary"/>, <see cref="AppData"/>,
/// <see cref="ExternalPurchaseToken"/> and <see cref="UnclaimInfo"/>.
/// </summary>
public sealed record NotificationPayload
{
    /// <summary>The notification type (required), for example <c>DID_RENEW</c>.</summary>
    public required string NotificationType { get; init; }

    /// <summary>The subtype, if any, for example <c>BILLING_RECOVERY</c>.</summary>
    public string? Subtype { get; init; }

    /// <summary>The unique ID of the notification. Use it to find duplicates.</summary>
    [JsonPropertyName("notificationUUID")]
    public required string NotificationUuid { get; init; }

    /// <summary>The notification version (<c>2.0</c>).</summary>
    public string? Version { get; init; }

    /// <summary>The date Apple signed the notification, in milliseconds since the Unix epoch.</summary>
    public required long SignedDate { get; init; }

    /// <summary>The app, environment and signed transaction data, for most notification types.</summary>
    public NotificationData? Data { get; init; }

    /// <summary>The summary of a renewal date extension request, as raw JSON.</summary>
    public JsonElement? Summary { get; init; }

    /// <summary>The app data, as raw JSON.</summary>
    public JsonElement? AppData { get; init; }

    /// <summary>The external purchase token, as raw JSON.</summary>
    public JsonElement? ExternalPurchaseToken { get; init; }

    /// <summary>The unclaimed seats information, as raw JSON.</summary>
    public JsonElement? UnclaimInfo { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("NotificationType = ").Append(NotificationType)
            .Append(", Subtype = ").Append(Subtype)
            .Append(", NotificationUuid = ").Append(NotificationUuid)
            .Append(", Version = ").Append(Version)
            .Append(", SignedDate = ").Append(SignedDate)
            .Append(", Data = ").Append(Data);
        return true;
    }
}
