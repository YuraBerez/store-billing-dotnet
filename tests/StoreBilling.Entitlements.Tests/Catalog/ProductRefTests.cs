namespace StoreBilling.Entitlements.Tests.Catalog;

public class ProductRefTests
{
    [Theory]
    [InlineData(null, null, "monthly", "intro", true)]
    [InlineData("monthly", null, "monthly", null, true)]
    [InlineData("monthly", null, "yearly", null, false)]
    [InlineData("monthly", null, null, null, false)]
    [InlineData(null, "intro", "monthly", "intro", true)]
    [InlineData(null, "intro", "monthly", null, false)]
    [InlineData("monthly", "intro", "monthly", "intro", true)]
    [InlineData("monthly", "intro", "monthly", "INTRO", false)]
    public void Matches_a_null_plan_or_offer_as_any_value(string? planId, string? offerId, string? itemPlanId, string? itemOfferId, bool expected)
    {
        var product = new ProductRef { Store = Store.GooglePlay, ProductId = "premium", PlanId = planId, OfferId = offerId };

        Assert.Equal(expected, product.Matches(new LineItem { ProductId = "premium", PlanId = itemPlanId, OfferId = itemOfferId }));
    }

    [Fact]
    public void Matches_the_product_id_ordinal()
    {
        var product = new ProductRef { Store = Store.AppStore, ProductId = "premium_monthly" };

        Assert.True(product.Matches(new LineItem { ProductId = "premium_monthly" }));
        Assert.False(product.Matches(new LineItem { ProductId = "Premium_Monthly" }));
        Assert.Throws<ArgumentNullException>(() => product.Matches(null!));
    }

    [Fact]
    public void Subject_user_has_the_default_type()
    {
        var subject = EntitlementSubject.User("user-0001");

        Assert.Equal(new EntitlementSubject("user", "user-0001"), subject);
        Assert.Equal("user", EntitlementSubject.DefaultType);
    }
}
