using System.Text;
using System.Text.Json;
using StoreBilling.AppStore.Serialization;

namespace StoreBilling.AppStore.Verification;

/// <summary>The parts of a compact JWS. Nothing in it is verified yet.</summary>
internal sealed record JwsParts(JwsHeader Header, byte[] Payload, byte[] Signature, byte[] SigningInput);

/// <summary>Splits a compact JWS and decodes its parts (base64url, header JSON).</summary>
internal static class JwsReader
{
    /// <summary>The largest accepted input, in characters.</summary>
    public const int MaxLength = 64 * 1024;

    public static JwsParts Read(string jws)
    {
        if (jws.Length > MaxLength)
        {
            throw Malformed("The signed data is larger than 64 KiB.");
        }

        var first = jws.IndexOf('.', StringComparison.Ordinal);
        var second = first < 0 ? -1 : jws.IndexOf('.', first + 1);
        if (first <= 0 || second <= first + 1 || second == jws.Length - 1 || jws.IndexOf('.', second + 1) >= 0)
        {
            throw Malformed("The signed data is not a compact JWS with three parts.");
        }

        var header = DecodeBase64Url(jws.AsSpan(0, first));
        var payload = DecodeBase64Url(jws.AsSpan(first + 1, second - first - 1));
        var signature = DecodeBase64Url(jws.AsSpan(second + 1));

        JwsHeader? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(header, AppStoreJsonContext.Default.JwsHeader);
        }
        catch (JsonException e)
        {
            throw Malformed("The JWS header is not valid JSON.", e);
        }

        if (parsed is null)
        {
            throw Malformed("The JWS header is empty.");
        }

        return new JwsParts(parsed, payload, signature, Encoding.ASCII.GetBytes(jws, 0, second));
    }

    /// <summary>Decodes base64url without padding. Any other character fails.</summary>
    internal static byte[] DecodeBase64Url(ReadOnlySpan<char> value)
    {
        if (value.Length % 4 == 1)
        {
            throw Malformed("A JWS part is not valid base64url.");
        }

        var buffer = new char[value.Length + ((4 - (value.Length % 4)) % 4)];
        for (var i = 0; i < value.Length; i++)
        {
            buffer[i] = value[i] switch
            {
                >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' => value[i],
                '-' => '+',
                '_' => '/',
                _ => throw Malformed("A JWS part is not valid base64url."),
            };
        }

        buffer.AsSpan(value.Length).Fill('=');
        try
        {
            return Convert.FromBase64CharArray(buffer, 0, buffer.Length);
        }
        catch (FormatException e)
        {
            throw Malformed("A JWS part is not valid base64url.", e);
        }
    }

    private static SignatureVerificationException Malformed(string message, Exception? inner = null) =>
        new(VerificationFailure.MalformedData, message, inner);
}
