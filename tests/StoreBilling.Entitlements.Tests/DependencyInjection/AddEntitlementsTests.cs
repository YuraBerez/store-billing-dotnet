using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.DependencyInjection;

public class AddEntitlementsTests
{
    [Fact]
    public async Task Registers_the_service_over_the_in_memory_stores_and_the_in_code_catalog()
    {
        var services = new ServiceCollection();
        services.AddStoreBilling().AddEntitlements(e => e
            .AddFeature("offline_maps")
            .AddFeature("no_ads", "No ads")
            .AddEntitlement("premium", "offline_maps", "no_ads")
            .MapProduct(Store.AppStore, "premium_monthly", "premium")
            .MapProduct(new ProductRef { Store = Store.GooglePlay, ProductId = "premium", PlanId = "monthly" }, "premium")
            .MapProduct(Store.GooglePlay, "trial_only")
            .Configure(o => o.CatalogCacheDuration = TimeSpan.FromSeconds(5))
            .UseInMemoryStore());
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        await using var scope = provider.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IEntitlementService>();
        var store = provider.GetRequiredService<IEntitlementStore>();
        var catalogStore = provider.GetRequiredService<IEntitlementCatalogStore>();
        await store.UpsertStoreGrantAsync(TestData.Subscription() with { ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) });

        Assert.True(await service.HasFeatureAsync(TestData.Alice, "no_ads"));
        Assert.IsType<InMemoryEntitlementStore>(store);
        Assert.Same(catalogStore, provider.GetRequiredService<IEntitlementCatalogProvider>());
        var catalog = await catalogStore.GetCatalogAsync();
        Assert.Equal("No ads", catalog.Features[1].DisplayName);
        Assert.Equal(3, catalog.Products.Count);
        Assert.Same(provider.GetRequiredService<EntitlementCatalogCache>(), provider.GetRequiredService<EntitlementCatalogCache>());
        Assert.Equal(TimeSpan.FromSeconds(5), provider.GetRequiredService<IOptions<EntitlementOptions>>().Value.CatalogCacheDuration);
        Assert.Equal(ServiceLifetime.Scoped, services.Single(d => d.ServiceType == typeof(IEntitlementService)).Lifetime);
    }

    [Fact]
    public async Task Without_a_store_the_in_code_catalog_is_a_read_only_provider()
    {
        var services = new ServiceCollection();
        services.AddStoreBilling().AddEntitlements(e => e
            .AddCatalog(TestData.Catalog())
            .AddEntitlement("extra"));
        await using var provider = services.BuildServiceProvider();

        var catalog = await provider.GetRequiredService<IEntitlementCatalogProvider>().GetCatalogAsync();

        Assert.Equal(3, catalog.Entitlements.Count);
        Assert.Null(provider.GetService<IEntitlementCatalogStore>());
        Assert.Null(provider.GetService<IEntitlementStore>());
    }

    [Fact]
    public async Task A_host_store_registered_before_is_kept()
    {
        var services = new ServiceCollection();
        var hostStore = new InMemoryEntitlementStore();
        services.AddSingleton<IEntitlementStore>(hostStore);
        services.AddStoreBilling().AddEntitlements(e => e.AddCatalog(TestData.Catalog()).UseInMemoryStore());
        await using var provider = services.BuildServiceProvider();

        Assert.Same(hostStore, provider.GetRequiredService<IEntitlementStore>());
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IEntitlementService>()
            .GrantAsync(new ManualGrantRequest(TestData.Alice, "premium", "test", "admin-0001"));
        Assert.Single(await hostStore.ListManualGrantsAsync(TestData.Alice, 0, 10));
    }

    [Fact]
    public async Task Admin_queries_resolve_to_the_registered_store_when_it_implements_them()
    {
        var services = new ServiceCollection();
        services.AddStoreBilling().AddEntitlements(e => e.AddCatalog(TestData.Catalog()).UseInMemoryStore());
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();

        Assert.Same(provider.GetRequiredService<IEntitlementStore>(), scope.ServiceProvider.GetRequiredService<IEntitlementAdminQueries>());
        Assert.Equal(ServiceLifetime.Scoped, services.Single(d => d.ServiceType == typeof(IEntitlementAdminQueries)).Lifetime);
    }

    [Fact]
    public async Task Admin_queries_are_null_for_a_host_store_without_them()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IEntitlementStore>(new InMemoryEntitlementStoreDecorator());
        services.AddStoreBilling().AddEntitlements(e => e.AddCatalog(TestData.Catalog()).UseInMemoryStore());
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        Assert.Null(scope.ServiceProvider.GetService<IEntitlementAdminQueries>());

        var withoutStore = new ServiceCollection();
        withoutStore.AddSingleton<IEntitlementStore>(new InMemoryEntitlementStore());
        withoutStore.AddStoreBilling().AddEntitlements(e => e.AddCatalog(TestData.Catalog()));
        await using var hostProvider = withoutStore.BuildServiceProvider();
        await using var hostScope = hostProvider.CreateAsyncScope();

        Assert.Null(hostScope.ServiceProvider.GetService<IEntitlementAdminQueries>());
    }

    [Fact]
    public void A_bad_catalog_fails_at_registration()
    {
        var services = new ServiceCollection();

        Assert.Throws<StoreConfigurationException>(() => services.AddStoreBilling().AddEntitlements(e => e
            .AddEntitlement("premium", "missing_feature")));
    }

    [Fact]
    public void Options_are_validated()
    {
        var services = new ServiceCollection();
        services.AddStoreBilling().AddEntitlements(e => e.Configure(o => o.CatalogCacheDuration = TimeSpan.FromSeconds(-1)));
        using var provider = services.BuildServiceProvider();

        var error = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<EntitlementOptions>>().Value);
        Assert.Contains("CatalogCacheDuration", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_environment_set_is_rejected()
    {
        var services = new ServiceCollection();
        services.AddStoreBilling().AddEntitlements(e => e.Configure(o => o.AcceptedEnvironments = StoreEnvironments.None));
        using var provider = services.BuildServiceProvider();

        var error = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<EntitlementOptions>>().Value);
        Assert.Contains("AcceptedEnvironments", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_registered_service_applies_snapshots_with_the_configured_options()
    {
        var services = new ServiceCollection();
        services.AddStoreBilling().AddEntitlements(e => e
            .AddFeature("offline_maps")
            .AddEntitlement("premium", "offline_maps")
            .MapProduct(Store.AppStore, "premium_monthly", "premium")
            .Configure(o => o.AcceptedEnvironments = StoreEnvironments.Sandbox)
            .UseInMemoryStore());
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IEntitlementService>();

        var result = await service.ApplyAsync(TestData.AppStoreSnapshot(), TestData.Alice, TestData.AliceToken, CancellationToken.None);

        Assert.Equal(ApplyOutcome.EnvironmentNotAccepted, result.Outcome);
    }

    [Fact]
    public void Defaults_are_thirty_seconds_and_the_registration_runs_once()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), new EntitlementOptions().CatalogCacheDuration);
        Assert.Equal(StoreEnvironments.Production | StoreEnvironments.Sandbox, new EntitlementOptions().AcceptedEnvironments);
        Assert.True(new EntitlementOptions().RequireAccountToken);
        var builder = new ServiceCollection().AddStoreBilling();
        builder.AddEntitlements(_ => { });

        Assert.Throws<InvalidOperationException>(() => builder.AddEntitlements(_ => { }));
        Assert.Throws<ArgumentNullException>(() => builder.AddEntitlements(null!));
        Assert.Throws<ArgumentNullException>(() => ((StoreBillingBuilder)null!).AddEntitlements(_ => { }));
    }

    [Fact]
    public void Builder_rejects_null_arguments()
    {
        new ServiceCollection().AddStoreBilling().AddEntitlements(e =>
        {
            Assert.NotNull(e.Services);
            Assert.Throws<ArgumentNullException>(() => e.AddCatalog(null!));
            Assert.Throws<ArgumentNullException>(() => e.MapProduct(null!, "premium"));
            Assert.Throws<ArgumentNullException>(() => e.Configure(null!));
            Assert.Throws<ArgumentNullException>(() => e.AddEntitlement("premium", null!));
        });
    }
}
