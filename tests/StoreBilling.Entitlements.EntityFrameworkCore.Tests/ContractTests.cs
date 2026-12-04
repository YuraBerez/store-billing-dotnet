using StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;
using StoreBilling.Entitlements.Tests.Storage;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Tests;

[Collection(PostgresTests.Name)]
public class EntityFrameworkEntitlementStoreContractTests(PostgresFixture postgres) : EntitlementStoreContract
{
    protected override async Task<IEntitlementStore> CreateStoreAsync() =>
        new PerCallEntitlementStore<TestDbContext>(await postgres.CreateDatabaseAsync());
}

[Collection(PostgresTests.Name)]
public class EntityFrameworkEntitlementCatalogStoreContractTests(PostgresFixture postgres) : EntitlementCatalogStoreContract
{
    protected override async Task<IEntitlementCatalogStore> CreateStoreAsync(EntitlementCatalog initial)
    {
        var store = new PerCallCatalogStore<TestDbContext>(await postgres.CreateDatabaseAsync(), initial);
        Assert.Equal(initial.Version, (await store.GetCatalogAsync()).Version);
        return store;
    }
}
