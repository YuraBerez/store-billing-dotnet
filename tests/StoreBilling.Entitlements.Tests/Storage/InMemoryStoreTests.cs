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
