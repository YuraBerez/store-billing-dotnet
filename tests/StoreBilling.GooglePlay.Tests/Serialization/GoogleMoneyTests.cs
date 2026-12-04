using StoreBilling.GooglePlay.Serialization;

namespace StoreBilling.GooglePlay.Tests.Serialization;

public class GoogleMoneyTests
{
    [Theory]
    [InlineData(4L, 990_000_000, "4.99")]
    [InlineData(0L, 500_000_000, "0.5")]
    [InlineData(-1L, -750_000_000, "-1.75")]
    [InlineData(0L, -1, "-0.000000001")]
    [InlineData(12L, 0, "12")]
    [InlineData(9_223_372_036_854_775_807L, 999_999_999, "9223372036854775807.999999999")]
    public void Units_and_nanos_are_added(long units, int nanos, string expected)
    {
        var amount = GoogleMoney.ToDecimal(new Money { CurrencyCode = "USD", Units = units, Nanos = nanos });

        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), amount);
    }

    [Fact]
    public void Missing_parts_are_zero()
    {
        Assert.Equal(0m, GoogleMoney.ToDecimal(new Money { CurrencyCode = "EUR" }));
        Assert.Equal(3m, GoogleMoney.ToDecimal(new Money { Units = 3 }));
        Assert.Equal(0.25m, GoogleMoney.ToDecimal(new Money { Nanos = 250_000_000 }));
    }

    [Fact]
    public void Null_is_null()
    {
        Assert.Null(GoogleMoney.ToDecimal(null));
    }

    [Theory]
    [InlineData(1L, -1)]
    [InlineData(-1L, 1)]
    [InlineData(0L, 1_000_000_000)]
    [InlineData(0L, -1_000_000_000)]
    public void Invalid_value_is_a_non_transient_api_error(long units, int nanos)
    {
        var e = Assert.Throws<StoreApiException>(() => GoogleMoney.ToDecimal(new Money { Units = units, Nanos = nanos }));

        Assert.False(e.IsTransient);
    }
}
