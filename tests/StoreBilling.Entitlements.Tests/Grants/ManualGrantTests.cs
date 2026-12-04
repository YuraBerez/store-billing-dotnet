using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Grants;

public class ManualGrantTests
{
    [Fact]
    public void StartsAt_is_inclusive_and_EndsAt_is_exclusive()
    {
        var grant = TestData.Manual() with { EndsAt = TestData.T0.AddDays(1) };

        Assert.False(grant.IsActive(TestData.T0.AddTicks(-1)));
        Assert.True(grant.IsActive(TestData.T0));
        Assert.True(grant.IsActive(TestData.T0.AddDays(1).AddTicks(-1)));
        Assert.False(grant.IsActive(TestData.T0.AddDays(1)));
    }

    [Fact]
    public void No_end_is_active_forever_and_a_revoke_ends_it()
    {
        var grant = TestData.Manual();

        Assert.True(grant.IsActive(DateTimeOffset.MaxValue));
        Assert.False((grant with { RevokedAt = TestData.T0.AddYears(1) }).IsActive(TestData.T0));
    }
}
