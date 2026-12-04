using System.Text.Json.Nodes;

namespace StoreBilling.GooglePlay.Tests.TestOidc;

/// <summary>Synthetic push token claims and the matching options.</summary>
internal static class PushClaims
{
    public const string Audience = "https://push.example.com/google-play";
    public const string Email = "pubsub-push@example.iam.gserviceaccount.com";
    public const string PackageName = "com.example.app";

    public static JsonObject Valid(DateTimeOffset? now = null)
    {
        var time = now ?? DateTimeOffset.UtcNow;
        return new JsonObject
        {
            ["iss"] = "https://accounts.google.com",
            ["aud"] = Audience,
            ["azp"] = "100000000000000000001",
            ["sub"] = "100000000000000000001",
            ["email"] = Email,
            ["email_verified"] = true,
            ["iat"] = time.ToUnixTimeSeconds(),
            ["exp"] = time.AddHours(1).ToUnixTimeSeconds(),
        };
    }
}
