namespace StoreBilling.Stripe.Tests;

public sealed class StripeIdsTests
{
    [Theory]
    [InlineData("evt_1QaBcD2eFgH3iJ4k")]
    [InlineData("sub_1QaBcD2eFgH3iJ4k")]
    [InlineData("pi_3QaBcD2eFgH3iJ4k")]
    [InlineData("cs_test_a1B2c3D4e5")]
    [InlineData("cs_live_a1B2c3D4e5")]
    [InlineData("in_1QaBcD2eFgH3iJ4k")]
    [InlineData("ch_3QaBcD2eFgH3iJ4k")]
    [InlineData("dp_1QaBcD2eFgH3iJ4k")]
    [InlineData("sub_sched_1QaBcD2eFgH3iJ4k")]
    [InlineData("a_b")]
    public void Real_shapes_pass(string id)
    {
        Assert.True(StripeIds.IsValid(id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("evt")]
    [InlineData("evt_")]
    [InlineData("_abc")]
    [InlineData("Evt_abc")]
    [InlineData("evt_a b")]
    [InlineData("evt_a/b")]
    [InlineData("evt_a%2Fb")]
    [InlineData("evt_..")]
    [InlineData("evt_a-b")]
    [InlineData("1vt_abc")]
    [InlineData("evt_ä")]
    public void Invalid_shapes_fail(string? id)
    {
        Assert.False(StripeIds.IsValid(id));
    }

    [Fact]
    public void Length_limit_is_255()
    {
        Assert.True(StripeIds.IsValid("evt_" + new string('a', 251)));
        Assert.False(StripeIds.IsValid("evt_" + new string('a', 252)));
    }
}
