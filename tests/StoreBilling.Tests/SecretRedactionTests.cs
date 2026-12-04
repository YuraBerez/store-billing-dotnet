namespace StoreBilling.Tests;

public class SecretRedactionTests
{
    private const string Secret = "synthetic-secret-value-123";

    [Fact]
    public void PurchaseProof_hides_the_token()
    {
        var text = new PurchaseProof(Store.GooglePlay, "premium_monthly", Secret).ToString();

        Assert.DoesNotContain(Secret, text);
        Assert.Contains("premium_monthly", text);
        Assert.Contains("Token = ***", text);
    }

    [Fact]
    public void PurchaseSnapshot_hides_the_purchase_token()
    {
        var snapshot = new PurchaseSnapshot
        {
            Store = Store.GooglePlay,
            Environment = StoreEnvironment.Production,
            PurchaseToken = Secret,
            LineItems = [new LineItem { ProductId = "premium_lifetime" }],
            State = PurchaseState.Purchased,
        };

        var text = snapshot.ToString();

        Assert.DoesNotContain(Secret, text);
        Assert.Contains("PurchaseToken = ***", text);
    }

    [Fact]
    public void SubscriptionSnapshot_hides_the_linked_purchase_token()
    {
        var snapshot = new SubscriptionSnapshot
        {
            Store = Store.GooglePlay,
            Environment = StoreEnvironment.Production,
            SubscriptionId = "sub-1",
            ProductIds = ["premium_monthly"],
            Status = SubscriptionStatus.Active,
            LinkedPurchaseToken = Secret,
        };

        var text = snapshot.ToString();

        Assert.DoesNotContain(Secret, text);
        Assert.Contains("LinkedPurchaseToken = ***", text);
    }

    [Fact]
    public void SubscriptionSnapshot_hides_a_Google_Play_purchase_token()
    {
        var snapshot = new SubscriptionSnapshot
        {
            Store = Store.GooglePlay,
            Environment = StoreEnvironment.Production,
            SubscriptionId = Secret,
            ProductIds = ["premium_monthly"],
            Status = SubscriptionStatus.Active,
        };

        var text = snapshot.ToString();

        Assert.DoesNotContain(Secret, text);
        Assert.Contains("SubscriptionId = ***", text);
    }

    [Fact]
    public void SubscriptionSnapshot_shows_an_App_Store_original_transaction_id()
    {
        var snapshot = new SubscriptionSnapshot
        {
            Store = Store.AppStore,
            Environment = StoreEnvironment.Production,
            SubscriptionId = "2000000123456789",
            ProductIds = ["premium_monthly"],
            Status = SubscriptionStatus.Active,
        };

        Assert.Contains("SubscriptionId = 2000000123456789", snapshot.ToString());
    }

    [Fact]
    public void Redacted_records_still_compare_by_value()
    {
        var a = new PurchaseProof(Store.AppStore, "premium_monthly", Secret);
        var b = new PurchaseProof(Store.AppStore, "premium_monthly", Secret);

        Assert.Equal(a, b);
    }
}
