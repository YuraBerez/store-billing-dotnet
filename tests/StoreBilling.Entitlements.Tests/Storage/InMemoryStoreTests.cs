namespace StoreBilling.Entitlements.Tests.Storage;

public class InMemoryEntitlementStoreTests : EntitlementStoreContract
{
    protected override Task<IEntitlementStore> CreateStoreAsync() => Task.FromResult<IEntitlementStore>(new InMemoryEntitlementStore());

    [Fact]
    public async Task Stored_items_do_not_change_when_the_caller_changes_its_list()
    {
        var store = new InMemoryEntitlementStore();
        var items = new List<LineItem> { new() { ProductId = "premium_monthly" } };
        await store.UpsertStoreGrantAsync(Fakes.TestData.Subscription() with { Items = items });

        items.Add(new LineItem { ProductId = "premium_yearly" });

        var found = await store.FindStoreGrantAsync(Store.AppStore, "1000000000000001");
        Assert.Single(found!.Items);
    }

    [Fact]
    public async Task A_second_manual_grant_with_the_same_id_is_rejected()
    {
        var store = new InMemoryEntitlementStore();
        var grant = Fakes.TestData.Manual();
        await store.AddManualGrantAsync(grant);

        await Assert.ThrowsAsync<ArgumentException>(() => store.AddManualGrantAsync(grant));
    }

    [Fact]
    public async Task The_default_FindManualGrant_pages_the_history_until_it_finds_the_grant()
    {
        var store = new PageCountingStore();
        var grants = Enumerable.Range(0, 250)
            .Select(i => Fakes.TestData.Manual() with { GrantedAt = Fakes.TestData.T0.AddMinutes(250 - i) })
            .ToList();
        foreach (var grant in grants)
        {
            await store.AddManualGrantAsync(grant);
        }

        IEntitlementStore contract = store;
        var found = await contract.FindManualGrantAsync(Fakes.TestData.Alice, grants[^1].Id);

        Assert.Equal(grants[^1], found);
        Assert.Equal([0, 100, 200], store.Skips);
        store.Skips.Clear();
        Assert.Null(await contract.FindManualGrantAsync(Fakes.TestData.Alice, Guid.NewGuid()));
        Assert.Equal([0, 100, 200], store.Skips);
        Assert.Null(await contract.FindManualGrantAsync(Fakes.TestData.Bob, grants[0].Id));
        await Assert.ThrowsAsync<ArgumentNullException>(() => contract.FindManualGrantAsync(null!, grants[0].Id));
    }

    /// <summary>A store without its own FindManualGrantAsync, so the default body runs.</summary>
    private sealed class PageCountingStore : Fakes.InMemoryEntitlementStoreDecorator
    {
        public List<int> Skips { get; } = [];

        public override Task<IReadOnlyList<ManualGrant>> ListManualGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default)
        {
            Assert.Equal(100, take);
            Skips.Add(skip);
            return base.ListManualGrantsAsync(subject, skip, take, ct);
        }
    }
}

public class InMemoryEntitlementCatalogStoreTests : EntitlementCatalogStoreContract
{
    protected override Task<IEntitlementCatalogStore> CreateStoreAsync(EntitlementCatalog initial) =>
        Task.FromResult<IEntitlementCatalogStore>(new InMemoryEntitlementCatalogStore(initial));

    [Fact]
    public async Task Starts_empty_without_a_catalog()
    {
        var store = new InMemoryEntitlementCatalogStore();

        Assert.Same(EntitlementCatalog.Empty, await store.GetCatalogAsync());
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.SaveCatalogAsync(null!, "v1"));
    }
}

public class InMemorySubscriptionEventTests : SubscriptionEventContract
{
    protected override Task<IEntitlementStore> CreateStoreAsync() => Task.FromResult<IEntitlementStore>(new InMemoryEntitlementStore());
}

public class InMemorySubscriptionStatisticsTests : SubscriptionStatisticsContract
{
    protected override Task<IEntitlementStore> CreateStoreAsync() => Task.FromResult<IEntitlementStore>(new InMemoryEntitlementStore());
}
