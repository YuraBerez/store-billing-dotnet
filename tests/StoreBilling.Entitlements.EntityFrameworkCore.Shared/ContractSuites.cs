using Microsoft.Extensions.DependencyInjection;
using StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;
using StoreBilling.Entitlements.Tests.Fakes;
using StoreBilling.Entitlements.Tests.Service;
using StoreBilling.Entitlements.Tests.Storage;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Tests;

// The store contract suites of StoreBilling.Entitlements.Tests on each database.
public abstract class StoreContractSuite(EntitlementsDatabase db) : EntitlementStoreContract
{
    protected override async Task<IEntitlementStore> CreateStoreAsync() =>
        new PerCallEntitlementStore<TestDbContext>(await db.CreateDatabaseAsync(), db);
}

public abstract class SubscriptionEventContractSuite(EntitlementsDatabase db) : SubscriptionEventContract
{
    protected override async Task<IEntitlementStore> CreateStoreAsync() =>
        new PerCallEntitlementStore<TestDbContext>(await db.CreateDatabaseAsync(), db);
}

public abstract class SubscriptionStatisticsContractSuite(EntitlementsDatabase db) : SubscriptionStatisticsContract
{
    protected override async Task<IEntitlementStore> CreateStoreAsync() =>
        new PerCallEntitlementStore<TestDbContext>(await db.CreateDatabaseAsync(), db);
}

public abstract class CatalogStoreContractSuite(EntitlementsDatabase db) : EntitlementCatalogStoreContract
{
    protected override async Task<IEntitlementCatalogStore> CreateStoreAsync(EntitlementCatalog initial)
    {
        var store = new PerCallCatalogStore<TestDbContext>(await db.CreateDatabaseAsync(), db, initial);
        Assert.Equal(initial.Version, (await store.GetCatalogAsync()).Version);
        return store;
    }
}

public abstract class LinkedGrantSubjectSuite(EntitlementsDatabase db) : LinkedGrantSubjectContract
{
    protected override async Task<IServiceCollection> CreateServicesAsync()
    {
        var database = await db.CreateDatabaseAsync();
        var services = new ServiceCollection();
        services.AddScoped(_ => database.CreateContext());
        services.AddStoreBilling().AddEntitlements(e => db.UseStore<TestDbContext>(e.AddCatalog(TestData.Catalog()), seedCatalogIfEmpty: true));
        return services;
    }
}
