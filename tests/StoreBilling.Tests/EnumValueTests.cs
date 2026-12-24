namespace StoreBilling.Tests;

public class EnumValueTests
{
    [Theory]
    [InlineData(Store.AppStore, 0)]
    [InlineData(Store.GooglePlay, 1)]
    [InlineData(Store.Stripe, 2)]
    [InlineData(Store.Paddle, 3)]
    public void Store_values_are_stable(Store store, int value)
    {
        Assert.Equal(value, (int)store);
    }

    [Fact]
    public void Store_members_are_added_at_the_end()
    {
        Assert.Equal(Enumerable.Range(0, 4), Enum.GetValues<Store>().Select(s => (int)s));
    }

    [Theory]
    [InlineData(VerificationFailure.Unknown, 0)]
    [InlineData(VerificationFailure.ProductMismatch, 7)]
    [InlineData(VerificationFailure.TimestampOutOfTolerance, 8)]
    public void VerificationFailure_values_are_stable(VerificationFailure failure, int value)
    {
        Assert.Equal(value, (int)failure);
    }

    [Fact]
    public void VerificationFailure_members_are_added_at_the_end()
    {
        Assert.Equal(Enumerable.Range(0, 9), Enum.GetValues<VerificationFailure>().Select(f => (int)f));
    }
}
