using System.Globalization;

namespace StoreBilling.GooglePlay.Serialization;

/// <summary>
/// Reads Google <c>google-datetime</c> values: RFC 3339 with 0 to 9 fractional digits. .NET reads
/// at most 7 digits, so the value is truncated to 100 ns.
/// </summary>
internal static class GoogleTime
{
    private const int MaxFractionDigits = 7;

    private static readonly string[] formats =
    [
        "yyyy'-'MM'-'dd'T'HH':'mm':'ssK",
        "yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'FFFFFFFK",
    ];

    /// <summary>
    /// Returns <see langword="null"/> for <see langword="null"/>. A value that cannot be read is a
    /// non-transient <see cref="StoreApiException"/>: the response is not valid.
    /// </summary>
    public static DateTimeOffset? Parse(string? value)
    {
        if (value is null)
        {
            return null;
        }

        if (TryParse(value, out var result))
        {
            return result;
        }

        throw new StoreApiException(Store.GooglePlay, "The Google Play response has a time value that is not valid RFC 3339.", isTransient: false);
    }

    public static bool TryParse(string value, out DateTimeOffset result)
    {
        result = default;
        if (value.Length is < 20 or > 64)
        {
            return false;
        }

        // RFC 3339 allows a lowercase "t" and "z".
        var normalized = TruncateFraction(value.ToUpperInvariant());
        if (normalized is null || !DateTimeOffset.TryParseExact(normalized, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return false;
        }

        // K accepts a value without an offset; RFC 3339 requires Z or an offset.
        if (normalized[^1] != 'Z' && normalized[^6] is not ('+' or '-'))
        {
            return false;
        }

        result = parsed.ToUniversalTime();
        return true;
    }

    /// <summary>Cuts the fraction to 7 digits. Returns <see langword="null"/> when the fraction has no digits or more than 9.</summary>
    private static string? TruncateFraction(string value)
    {
        var dot = value.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0)
        {
            return value;
        }

        var end = dot + 1;
        while (end < value.Length && char.IsAsciiDigit(value[end]))
        {
            end++;
        }

        var digits = end - dot - 1;
        if (digits is 0 or > 9)
        {
            return null;
        }

        if (digits <= MaxFractionDigits)
        {
            return value;
        }

        return string.Concat(value.AsSpan(0, dot + 1 + MaxFractionDigits), value.AsSpan(end));
    }
}
