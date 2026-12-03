using System.Text.Json.Serialization;
using StoreBilling.AppStore.Models;
using StoreBilling.AppStore.Verification;

namespace StoreBilling.AppStore.Serialization;

/// <summary>Source-generated System.Text.Json metadata for the App Store payloads.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(JwsHeader))]
[JsonSerializable(typeof(JwsTransaction))]
[JsonSerializable(typeof(JwsRenewalInfo))]
[JsonSerializable(typeof(NotificationPayload))]
[JsonSerializable(typeof(NotificationBlockIdentity))]
[JsonSerializable(typeof(TransactionInfoResponse))]
[JsonSerializable(typeof(HistoryResponse))]
[JsonSerializable(typeof(StatusResponse))]
[JsonSerializable(typeof(SendTestNotificationResponse))]
[JsonSerializable(typeof(NotificationHistoryBody))]
[JsonSerializable(typeof(NotificationHistoryResponse))]
[JsonSerializable(typeof(ErrorResponse))]
internal sealed partial class AppStoreJsonContext : JsonSerializerContext;
