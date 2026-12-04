using System.Text.Json.Serialization;
using StoreBilling.GooglePlay.Models;
using StoreBilling.GooglePlay.Verification;

namespace StoreBilling.GooglePlay.Serialization;

/// <summary>
/// Source-generated System.Text.Json metadata for the Google Play payloads. Google sends int64
/// values as strings, so numbers are also read from strings.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(SubscriptionPurchaseV2))]
[JsonSerializable(typeof(ProductPurchaseV2))]
[JsonSerializable(typeof(DeveloperNotification))]
[JsonSerializable(typeof(VoidedPurchasesListResponse))]
[JsonSerializable(typeof(GoogleErrorResponse))]
[JsonSerializable(typeof(PubSubPushEnvelope))]
[JsonSerializable(typeof(JwtHeader))]
[JsonSerializable(typeof(PushTokenClaims))]
internal sealed partial class GooglePlayJsonContext : JsonSerializerContext;
