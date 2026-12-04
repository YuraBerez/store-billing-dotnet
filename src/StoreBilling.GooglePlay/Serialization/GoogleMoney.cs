namespace StoreBilling.GooglePlay.Serialization;

/// <summary>Converts a Google <see cref="Money"/> value to a decimal amount.</summary>
internal static class GoogleMoney
{
    private const int MaxNanos = 999_999_999;
    private const decimal NanosPerUnit = 1_000_000_000m;

    /// <summary>
    /// Returns <c>units + nanos / 10^9</c>, or <see langword="null"/> when <paramref name="money"/>
    /// is <see langword="null"/>. Nanos out of range, or with a sign other than the sign of units, is a
    /// non-transient <see cref="StoreApiException"/>.
    /// </summary>
    public static decimal? ToDecimal(Money? money)
    {
        if (money is null)
        {
            return null;
        }

        var units = money.Units ?? 0;
        var nanos = money.Nanos ?? 0;
        if (nanos is > MaxNanos or < -MaxNanos || (units > 0 && nanos < 0) || (units < 0 && nanos > 0))
        {
            throw new StoreApiException(Store.GooglePlay, "The Google Play response has a money value that is not valid.", isTransient: false);
        }

        return units + (nanos / NanosPerUnit);
    }
}
