namespace StoreBilling.Entitlements.Tests.Storage;

public class StatisticsDaysTests
{
    private static readonly DateOnly Day = new(2026, 3, 10);

    [Theory]
    [InlineData(0)]
    [InlineData(14)]
    [InlineData(-12)]
    public void A_day_starts_at_the_local_midnight_converted_to_utc(int hours)
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.FromHours(hours), "t", "t");

        var days = StatisticsDays.Bounds(Day, Day.AddDays(1), zone);

        Assert.Equal(2, days.Count);
        Assert.Equal(new DateTimeOffset(2026, 3, 10, 0, 0, 0, TimeSpan.Zero) - TimeSpan.FromHours(hours), days[0].StartsAt);
        Assert.Equal(days[0].EndsAt, days[1].StartsAt);
        Assert.Equal(TimeSpan.FromDays(1), days[0].EndsAt - days[0].StartsAt);
    }

    [Fact]
    public void A_day_with_a_time_change_has_23_or_25_hours()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

        var spring = StatisticsDays.Bounds(new DateOnly(2026, 3, 29), new DateOnly(2026, 3, 29), zone)[0];
        var autumn = StatisticsDays.Bounds(new DateOnly(2026, 10, 25), new DateOnly(2026, 10, 25), zone)[0];

        Assert.Equal(TimeSpan.FromHours(23), spring.EndsAt - spring.StartsAt);
        Assert.Equal(TimeSpan.FromHours(25), autumn.EndsAt - autumn.StartsAt);
    }

    [Fact]
    public void A_midnight_that_does_not_exist_moves_to_the_first_valid_time()
    {
        // Havana moves its clocks at midnight: 2026-03-08 00:00 does not exist.
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Havana");

        var days = StatisticsDays.Bounds(new DateOnly(2026, 3, 7), new DateOnly(2026, 3, 8), zone);

        Assert.Equal(days[0].EndsAt, days[1].StartsAt);
        Assert.True(days[1].EndsAt > days[1].StartsAt);
    }

    [Fact]
    public void Counting_puts_each_row_in_the_interval_that_holds_it()
    {
        var t = new DateTimeOffset(2026, 3, 10, 0, 0, 0, TimeSpan.Zero);
        var bounds = new[] { (t, t.AddDays(1)), (t.AddDays(1), t.AddDays(2)), (t.AddDays(5), t.AddDays(6)) };
        var events = new[]
        {
            new StatEvent(SubscriptionEventType.Started, true, t),
            new StatEvent(SubscriptionEventType.Started, false, t.AddDays(1).AddTicks(-1)),
            new StatEvent(SubscriptionEventType.Expired, false, t.AddDays(1)),
            new StatEvent(SubscriptionEventType.Expired, false, t.AddDays(3)),
            new StatEvent(SubscriptionEventType.Refunded, false, t.AddDays(5)),
            new StatEvent(SubscriptionEventType.Started, false, t.AddDays(-1)),
        };

        var counts = StatisticsMath.Count(events, [new StatTrial(t.AddDays(5), true)], bounds);

        Assert.Equal([2, 0, 0], counts.Select(c => c.Started));
        Assert.Equal([1, 0, 0], counts.Select(c => c.StartedTrials));
        Assert.Equal([0, 1, 0], counts.Select(c => c.Expired));
        Assert.Equal([0, 1, 1], counts.Select(c => c.Lost));
        Assert.Equal([0, 0, 1], counts.Select(c => c.TrialConverted));
    }
}
