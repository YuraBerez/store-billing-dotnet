namespace StoreBilling.Tests;

public class CompositeSubscriptionVerifierTests
{
    private sealed class FakeVerifier(Store store) : IStoreVerifier
    {
        public Store Store { get; } = store;

        public int Calls { get; private set; }

        public Task<SubscriptionSnapshot> VerifySubscriptionAsync(PurchaseProof proof, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new SubscriptionSnapshot
            {
                Store = Store,
                Environment = StoreEnvironment.Sandbox,
                SubscriptionId = "sub-1",
                ProductIds = [proof.ProductId],
                Status = SubscriptionStatus.Active,
            });
        }

        public Task<PurchaseSnapshot> VerifyPurchaseAsync(PurchaseProof proof, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new PurchaseSnapshot
            {
                Store = Store,
                Environment = StoreEnvironment.Sandbox,
                LineItems = [new LineItem { ProductId = proof.ProductId }],
                State = PurchaseState.Purchased,
            });
        }

        public Task AcknowledgeAsync(PurchaseProof proof, CancellationToken ct = default)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Routes_each_call_to_the_verifier_of_the_proof_store()
    {
        var apple = new FakeVerifier(Store.AppStore);
        var google = new FakeVerifier(Store.GooglePlay);
        var composite = new CompositeSubscriptionVerifier([apple, google]);
        var proof = new PurchaseProof(Store.GooglePlay, "premium_monthly", "token");

        var subscription = await composite.VerifySubscriptionAsync(proof);
        var purchase = await composite.VerifyPurchaseAsync(proof);
        await composite.AcknowledgeAsync(proof);

        Assert.Equal(Store.GooglePlay, subscription.Store);
        Assert.Equal(Store.GooglePlay, purchase.Store);
        Assert.Equal(3, google.Calls);
        Assert.Equal(0, apple.Calls);
    }

    [Fact]
    public async Task Missing_verifier_throws_a_configuration_exception()
    {
        var composite = new CompositeSubscriptionVerifier([new FakeVerifier(Store.AppStore)]);
        var proof = new PurchaseProof(Store.GooglePlay, "premium_monthly", "token");

        await Assert.ThrowsAsync<StoreConfigurationException>(() => composite.VerifySubscriptionAsync(proof));
        await Assert.ThrowsAsync<StoreConfigurationException>(() => composite.VerifyPurchaseAsync(proof));
        await Assert.ThrowsAsync<StoreConfigurationException>(() => composite.AcknowledgeAsync(proof));
    }

    [Fact]
    public void Two_verifiers_for_one_store_throw_a_configuration_exception() =>
        Assert.Throws<StoreConfigurationException>(() =>
            new CompositeSubscriptionVerifier([new FakeVerifier(Store.AppStore), new FakeVerifier(Store.AppStore)]));

    [Fact]
    public async Task Null_arguments_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new CompositeSubscriptionVerifier(null!));
        var composite = new CompositeSubscriptionVerifier([]);
        await Assert.ThrowsAsync<ArgumentNullException>(() => composite.VerifySubscriptionAsync(null!));
    }
}
