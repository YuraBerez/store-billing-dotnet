namespace StoreBilling.Tests;

public class NotificationKindTests
{
    [Theory]
    [InlineData(NotificationKind.Unknown, 0)]
    [InlineData(NotificationKind.SeatsChanged, 25)]
    [InlineData(NotificationKind.SubscriptionOnHold, 26)]
    [InlineData(NotificationKind.SubscriptionPaused, 27)]
    [InlineData(NotificationKind.SubscriptionPauseScheduleChanged, 28)]
    [InlineData(NotificationKind.SubscriptionPendingPurchaseCanceled, 29)]
    [InlineData(NotificationKind.PurchaseCanceled, 30)]
    [InlineData(NotificationKind.RefundReviewRequested, 31)]
    [InlineData(NotificationKind.SubscriptionUpdated, 32)]
    public void Numeric_values_are_stable(NotificationKind kind, int value)
    {
        Assert.Equal(value, (int)kind);
    }

    [Fact]
    public void New_members_are_added_at_the_end()
    {
        var values = Enum.GetValues<NotificationKind>().Select(k => (int)k).ToArray();

        Assert.Equal(Enumerable.Range(0, 33), values);
    }
}
