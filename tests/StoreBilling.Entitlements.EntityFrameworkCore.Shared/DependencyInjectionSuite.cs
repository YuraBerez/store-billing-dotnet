using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Tests;

public abstract class DependencyInjectionSuite(EntitlementsDatabase db)
{
    private static readonly DateTimeOffset Now = TestData.T0.AddDays(1);

    [Fact]
    public async Task Registers_scoped_stores_over_the_host_context_and_seeds_the_in_code_catalog()
    {
        var database = await db.CreateDatabaseAsync();
        var services = Services(database, seed: true);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        await using (var scope = provider.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IEntitlementStore>();
            var catalogStore = scope.ServiceProvider.GetRequiredService<IEntitlementCatalogStore>();
            var service = scope.ServiceProvider.GetRequiredService<IEntitlementService>();

            Assert.IsAssignableFrom<EntityFrameworkEntitlementStore>(store);
            Assert.IsAssignableFrom<EntityFrameworkEntitlementCatalogStore>(scope.ServiceProvider.GetRequiredService<EntityFrameworkEntitlementCatalogStore>());
            Assert.Same(store, scope.ServiceProvider.GetRequiredService<IEntitlementAdminQueries>());
            Assert.Same(store, scope.ServiceProvider.GetRequiredService<ISubscriptionStatisticsQueries>());
            Assert.Same(catalogStore, scope.ServiceProvider.GetRequiredService<IEntitlementCatalogProvider>());
            var result = await service.ApplyAsync(TestData.AppStoreSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);
            Assert.Equal(ApplyOutcome.Applied, result.Outcome);
            Assert.True(await service.HasFeatureAsync(TestData.Alice, "no_ads"));
        }

        await using var context = database.CreateContext();
        var stored = await db.CreateCatalogStore(context).GetCatalogAsync();
        Assert.Equal(3, stored.Features.Count);
        foreach (var type in new[] { typeof(IEntitlementStore), typeof(IEntitlementAdminQueries), typeof(IEntitlementCatalogStore), typeof(IEntitlementCatalogProvider), typeof(IEntitlementService) })
        {
            Assert.Equal(ServiceLifetime.Scoped, services.Single(d => d.ServiceType == type).Lifetime);
        }
    }

    [Fact]
    public async Task Without_the_seed_an_empty_database_has_an_empty_catalog()
    {
        var database = await db.CreateDatabaseAsync();
        await using var provider = Services(database, seed: false).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var catalog = await scope.ServiceProvider.GetRequiredService<IEntitlementCatalogProvider>().GetCatalogAsync();

        Assert.Same(EntitlementCatalog.Empty, catalog);
    }

    [Fact]
    public async Task A_catalog_save_is_seen_at_once_in_this_process()
    {
        var database = await db.CreateDatabaseAsync();
        var services = Services(database, seed: true);
        services.Configure<EntitlementOptions>(o => o.CatalogCacheDuration = TimeSpan.FromHours(1));
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IEntitlementService>();
            await service.ApplyAsync(TestData.AppStoreSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);
            Assert.True(await service.HasFeatureAsync(TestData.Alice, "no_ads"));
        }

        await using (var scope = provider.CreateAsyncScope())
        {
            var catalogStore = scope.ServiceProvider.GetRequiredService<IEntitlementCatalogStore>();
            var current = await catalogStore.GetCatalogAsync();
            Assert.True(await catalogStore.SaveCatalogAsync(EntitlementCatalog.Empty, current.Version));
        }

        await using (var scope = provider.CreateAsyncScope())
        {
            Assert.False(await scope.ServiceProvider.GetRequiredService<IEntitlementService>().HasFeatureAsync(TestData.Alice, "no_ads"));
        }
    }

    [Fact]
    public async Task A_catalog_save_inside_a_host_transaction_leaves_the_cache_to_the_host()
    {
        var database = await db.CreateDatabaseAsync();
        var services = Services(database, seed: true);
        services.Configure<EntitlementOptions>(o => o.CatalogCacheDuration = TimeSpan.FromHours(1));
        await using var provider = services.BuildServiceProvider();
        var cache = provider.GetRequiredService<EntitlementCatalogCache>();
        await ApplyAsync(provider);
        Assert.True(await HasNoAdsAsync(provider));

        // Rollback: the cache is not cleared, and the rolled-back catalog is never seen.
        await using (var scope = provider.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            var catalogStore = scope.ServiceProvider.GetRequiredService<IEntitlementCatalogStore>();
            var current = await catalogStore.GetCatalogAsync();
            await using var transaction = await context.Database.BeginTransactionAsync();
            Assert.True(await catalogStore.SaveCatalogAsync(EntitlementCatalog.Empty, current.Version));
            Assert.True(await HasNoAdsAsync(provider));
            await transaction.RollbackAsync();
        }

        cache.Invalidate();
        Assert.True(await HasNoAdsAsync(provider));

        // Commit: the host clears the cache after its commit.
        await using (var scope = provider.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            var catalogStore = scope.ServiceProvider.GetRequiredService<IEntitlementCatalogStore>();
            var current = await catalogStore.GetCatalogAsync();
            await using var transaction = await context.Database.BeginTransactionAsync();
            Assert.True(await catalogStore.SaveCatalogAsync(EntitlementCatalog.Empty, current.Version));
            await transaction.CommitAsync();
        }

        Assert.True(await HasNoAdsAsync(provider));
        cache.Invalidate();
        Assert.False(await HasNoAdsAsync(provider));
    }

    [Fact]
    public async Task Parallel_applies_in_random_order_end_with_the_newest_snapshot()
    {
        var database = await db.CreateDatabaseAsync();
        await using var provider = Services(database, seed: true).BuildServiceProvider();
        var snapshots = Enumerable.Range(1, 50)
            .Select(i => TestData.AppStoreSnapshot(i == 50 ? SubscriptionStatus.Expired : SubscriptionStatus.Active, observedAt: TestData.T0.AddSeconds(i)))
            .OrderBy(_ => Random.Shared.Next())
            .ToList();

        await Task.WhenAll(snapshots.Select(s => Task.Run(async () =>
        {
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IEntitlementService>().ApplyAsync(s, TestData.Alice, TestData.AliceToken, CancellationToken.None);
        })));

        await using var check = provider.CreateAsyncScope();
        var grant = await check.ServiceProvider.GetRequiredService<IEntitlementStore>().FindStoreGrantAsync(Store.AppStore, "1000000000000001");
        Assert.Equal(TestData.T0.AddSeconds(50), grant!.ObservedAt);
        Assert.Equal(SubscriptionStatus.Expired, grant.SubscriptionStatus);
        Assert.False(await check.ServiceProvider.GetRequiredService<IEntitlementService>().HasFeatureAsync(TestData.Alice, "no_ads"));
    }

    [Fact]
    public void Stores_registered_by_the_host_are_kept()
    {
        var services = new ServiceCollection();
        var hostStore = new InMemoryEntitlementStore();
        services.AddSingleton<IEntitlementStore>(hostStore);
        services.AddStoreBilling().AddEntitlements(e => db.UseStore<TestDbContext>(e));

        Assert.Same(hostStore, Assert.Single(services, d => d.ServiceType == typeof(IEntitlementStore)).ImplementationInstance);
        Assert.Throws<ArgumentNullException>(() => db.UseStore<TestDbContext>(null!));
    }

    private static async Task ApplyAsync(ServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IEntitlementService>().ApplyAsync(TestData.AppStoreSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);
    }

    private static async Task<bool> HasNoAdsAsync(ServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IEntitlementService>().HasFeatureAsync(TestData.Alice, "no_ads");
    }

    private ServiceCollection Services(TestDatabase<TestDbContext> database, bool seed)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        services.AddScoped(_ => database.CreateContext());
        services.AddStoreBilling().AddEntitlements(e => db.UseStore<TestDbContext>(e.AddCatalog(TestData.Catalog()), seedCatalogIfEmpty: seed));
        return services;
    }
}
