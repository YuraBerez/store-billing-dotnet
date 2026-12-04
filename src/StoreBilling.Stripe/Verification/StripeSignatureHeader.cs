using System.Globalization;

namespace StoreBilling.Stripe.Verification;

/// <summary>The parsed <c>Stripe-Signature</c> header: one timestamp and every well-formed <c>v1</c> signature.</summary>
internal sealed class StripeSignatureHeader
{
    /// <summary>The largest accepted header, in characters.</summary>
    public const int MaxLength = 8 * 1024;

    private const int SignatureHexLength = 64;

    private StripeSignatureHeader(long timestamp, List<byte[]> signatures)
    {
        Timestamp = timestamp;
        Signatures = signatures;
    }

    /// <summary>The <c>t</c> value in Unix seconds.</summary>
    public long Timestamp { get; }

    /// <summary>The decoded <c>v1</c> values (32 bytes each).</summary>
    public IReadOnlyList<byte[]> Signatures { get; }

    /// <summary>
    /// Parses the header. <c>v0</c> and unknown keys are ignored (downgrade protection); a <c>v1</c>
    /// that is not 64 hex characters is ignored. Returns <see langword="null"/> when there is no
    /// single valid <c>t</c> or no valid <c>v1</c>.
    /// </summary>
    public static StripeSignatureHeader? Parse(string? header)
    {
        if (string.IsNullOrWhiteSpace(header) || header.Length > MaxLength)
        {
            return null;
        }

        long? timestamp = null;
        var signatures = new List<byte[]>();
        foreach (var part in header.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            var key = part.AsSpan(0, separator).Trim();
            var value = part.AsSpan(separator + 1).Trim();
            if (key.SequenceEqual("t"))
            {
                if (timestamp is not null
                    || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var t))
                {
                    return null;
                }

                timestamp = t;
            }
            else if (key.SequenceEqual("v1") && value.Length == SignatureHexLength && IsHex(value))
            {
                signatures.Add(Convert.FromHexString(value));
            }
        }

        return timestamp is null || signatures.Count == 0 ? null : new StripeSignatureHeader(timestamp.Value, signatures);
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
