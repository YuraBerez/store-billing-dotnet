using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoreBilling.GooglePlay.Verification;

/// <summary>The protected header of a push token. Only the algorithm is read.</summary>
internal sealed record JwtHeader
{
    public string? Alg { get; init; }
}

/// <summary>The claims of a push token that <c>Google.Apis.Auth</c> does not check.</summary>
internal sealed record PushTokenClaims
{
    /// <summary>A string or an array of strings.</summary>
    public JsonElement? Aud { get; init; }

    public string? Email { get; init; }

    /// <summary>A boolean or the string <c>"true"</c>.</summary>
    [JsonPropertyName("email_verified")]
    public JsonElement? EmailVerified { get; init; }

    public bool IsEmailVerified => EmailVerified is { } value && (value.ValueKind == JsonValueKind.True
        || (value.ValueKind == JsonValueKind.String && string.Equals(value.GetString(), "true", StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// <see langword="true"/> when <c>aud</c> is <paramref name="audience"/>, or a non-empty array
    /// in which every value is <paramref name="audience"/> (ordinal comparison).
    /// </summary>
    public bool HasOnlyAudience(string audience)
    {
        if (Aud is not { } aud)
        {
            return false;
        }

        if (aud.ValueKind == JsonValueKind.String)
        {
            return string.Equals(aud.GetString(), audience, StringComparison.Ordinal);
        }

        if (aud.ValueKind != JsonValueKind.Array || aud.GetArrayLength() == 0)
        {
            return false;
        }

        foreach (var item in aud.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !string.Equals(item.GetString(), audience, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
