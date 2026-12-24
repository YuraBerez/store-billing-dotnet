using System.Globalization;

namespace StoreBilling.Paddle.Verification;

/// <summary>The parsed <c>Paddle-Signature</c> header: one timestamp and every well-formed <c>h1</c> signature.</summary>
internal sealed class PaddleSignatureHeader
{
    /// <summary>The largest accepted header, in characters.</summary>
    public const int MaxLength = 8 * 1024;

    private const int SignatureHexLength = 64;

    private PaddleSignatureHeader(long timestamp, List<byte[]> signatures)
    {
        Timestamp = timestamp;
        Signatures = signatures;
    }

    /// <summary>The <c>ts</c> value in Unix seconds.</summary>
    public long Timestamp { get; }

    /// <summary>The decoded <c>h1</c> values (32 bytes each).</summary>
    public IReadOnlyList<byte[]> Signatures { get; }

    /// <summary>
    /// Parses <c>ts=…;h1=…[;h1=…]</c>. Unknown keys are ignored; an <c>h1</c> that is not 64 hex characters
    /// is ignored. Returns <see langword="null"/> when there is no single valid <c>ts</c> or no valid <c>h1</c>.
    /// </summary>
    public static PaddleSignatureHeader? Parse(string? header)
    {
        if (string.IsNullOrWhiteSpace(header) || header.Length > MaxLength)
        {
            return null;
        }

        long? timestamp = null;
        var signatures = new List<byte[]>();
        foreach (var part in header.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            var key = part.AsSpan(0, separator).Trim();
            var value = part.AsSpan(separator + 1).Trim();
            if (key.SequenceEqual("ts"))
            {
                if (timestamp is not null
                    || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ts))
                {
                    return null;
                }

                timestamp = ts;
            }
            else if (key.SequenceEqual("h1") && value.Length == SignatureHexLength && IsHex(value))
            {
                signatures.Add(Convert.FromHexString(value));
            }
        }

        return timestamp is null || signatures.Count == 0 ? null : new PaddleSignatureHeader(timestamp.Value, signatures);
    }

    private static bool IsHex(ReadOnlySpan<char> value)
    {
        foreach (var c in value)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}
