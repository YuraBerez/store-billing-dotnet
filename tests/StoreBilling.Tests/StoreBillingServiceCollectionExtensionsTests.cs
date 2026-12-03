using Microsoft.Extensions.DependencyInjection;

namespace StoreBilling.Tests;

public class StoreBillingServiceCollectionExtensionsTests
{
    [Fact]
    public void AddStoreBilling_registers_the_composite_and_the_system_clock()
    {
        var services = new ServiceCollection();

        var builder = services.AddStoreBilling();

        Assert.Same(services, builder.Services);
        using var provider = services.BuildServiceProvider();
        Assert.IsType<CompositeSubscriptionVerifier>(provider.GetRequiredService<ISubscriptionVerifier>());
        Assert.Same(TimeProvider.System, provider.GetRequiredService<TimeProvider>());
    }

    [Fact]
    public void AddStoreBilling_keeps_a_registered_clock_and_can_run_twice()
    {
        var services = new ServiceCollection();
        var clock = new FixedClock();
        services.AddSingleton<TimeProvider>(clock);

        services.AddStoreBilling();
        services.AddStoreBilling();

        Assert.Single(services, d => d.ServiceType == typeof(ISubscriptionVerifier));
        using var provider = services.BuildServiceProvider();
        Assert.Same(clock, provider.GetRequiredService<TimeProvider>());
    }

    [Fact]
    public async Task Composite_uses_the_registered_store_verifiers()
    {
        var services = new ServiceCollection();
        services.AddStoreBilling();
        services.AddSingleton<IStoreVerifier>(new AcceptingVerifier());
        using var provider = services.BuildServiceProvider();

        var verifier = provider.GetRequiredService<ISubscriptionVerifier>();
        var snapshot = await verifier.VerifyPurchaseAsync(new PurchaseProof(Store.GooglePlay, "premium", "token"));

        Assert.Equal(Store.GooglePlay, snapshot.Store);
    }

    [Fact]
    public void AddStoreBilling_rejects_null()
    {
        Assert.Throws<ArgumentNullException>(() => StoreBillingServiceCollectionExtensions.AddStoreBilling(null!));
    }

    private sealed class FixedClock : TimeProvider;

    private sealed class AcceptingVerifier : IStoreVerifier
    {
        public Store Store => Store.GooglePlay;

        public Task<SubscriptionSnapshot> VerifySubscriptionAsync(PurchaseProof proof, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<PurchaseSnapshot> VerifyPurchaseAsync(PurchaseProof proof, CancellationToken ct = default) =>
            Task.FromResult(new PurchaseSnapshot
            {
                Store = Store,
                Environment = StoreEnvironment.Production,
                LineItems = [new LineItem { ProductId = proof.ProductId }],
                State = PurchaseState.Purchased,
            });

        public Task AcknowledgeAsync(PurchaseProof proof, CancellationToken ct = default) => Task.CompletedTask;
    }
}
