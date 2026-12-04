using StoreBilling.GooglePlay.Serialization;

namespace StoreBilling.GooglePlay.Tests.Serialization;

public class GoogleTimeTests
{
    [Theory]
    [InlineData("2026-03-01T10:20:30Z", 0)]
    [InlineData("2026-03-01T10:20:30.123Z", 1_230_000)]
    [InlineData("2026-03-01T10:20:30.123456Z", 1_234_560)]
    [InlineData("2026-03-01T10:20:30.1234567Z", 1_234_567)]
    [InlineData("2026-03-01T10:20:30.123456789Z", 1_234_567)]
    [InlineData("2026-03-01T10:20:30.999999999Z", 9_999_999)]
    public void Fraction_with_0_to_9_digits_is_read_and_truncated(string value, long ticksAfterSecond)
    {
        var expected = new DateTimeOffset(2026, 3, 1, 10, 20, 30, TimeSpan.Zero).AddTicks(ticksAfterSecond);

        Assert.Equal(expected, GoogleTime.Parse(value));
    }

    [Theory]
    [InlineData("2026-03-01T12:20:30+02:00")]
    [InlineData("2026-03-01T05:20:30.000-05:00")]
    [InlineData("2026-03-01T10:20:30z")]
    public void Offsets_are_converted_to_utc(string value)
    {
        var parsed = GoogleTime.Parse(value);

        Assert.Equal(new DateTimeOffset(2026, 3, 1, 10, 20, 30, TimeSpan.Zero), parsed);
        Assert.Equal(TimeSpan.Zero, parsed!.Value.Offset);
    }

    [Fact]
    public void Null_is_null()
    {
        Assert.Null(GoogleTime.Parse(null));
    }

    [Theory]
    [InlineData("")]
    [InlineData("2026-03-01")]
    [InlineData("2026-03-01T10:20:30")]
    [InlineData("2026-03-01T10:20:30.Z")]
    [InlineData("2026-03-01T10:20:30.1234567890Z")]
    [InlineData("2026-03-01 10:20:30Z")]
    [InlineData("2026-13-01T10:20:30Z")]
    [InlineData("1772360430")]
    [InlineData("not a time value at all")]
    public void Invalid_value_is_a_non_transient_api_error(string value)
    {
        var e = Assert.Throws<StoreApiException>(() => GoogleTime.Parse(value));

        Assert.False(e.IsTransient);
        Assert.Equal(Store.GooglePlay, e.Store);
    }

    [Fact]
    public void Very_long_value_is_rejected()
    {
        Assert.False(GoogleTime.TryParse("2026-03-01T10:20:30." + new string('1', 60) + "Z", out _));
    }
}
