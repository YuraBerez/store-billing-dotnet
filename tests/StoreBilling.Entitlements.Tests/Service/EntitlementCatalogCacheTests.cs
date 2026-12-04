using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Service;

public class EntitlementCatalogCacheTests
{
    private readonly FakeTimeProvider clock = new(TestData.T0);
    private readonly ListLoggerFactory logs = new();
    private readonly CountingProvider provider = new(TestData.Catalog("v1"));

    [Fact]
    public async Task Loads_the_catalog_once_for_the_cache_duration()
    {
        var cache = CreateCache(TimeSpan.FromSeconds(30));

        var first = await cache.GetCatalogAsync(provider, default);
        clock.Advance(TimeSpan.FromSeconds(29));
        var second = await cache.GetCatalogAsync(provider, default);

        Assert.Same(first, second);
        Assert.Equal(1, provider.Loads);
    }

    [Fact]
    public async Task Reloads_after_the_duration_and_keeps_the_instance_of_the_same_version()
    {
        var cache = CreateCache(TimeSpan.FromSeconds(30));
        var first = await cache.GetCatalogAsync(provider, default);
        provider.Catalog = TestData.Catalog("v1");

        clock.Advance(TimeSpan.FromSeconds(30));
        var second = await cache.GetCatalogAsync(provider, default);

        Assert.Equal(2, provider.Loads);
        Assert.Same(first, second);
        Assert.Single(logs.Entries, e => e.EventId.Id == 6005);
    }

    [Fact]
    public async Task A_new_version_replaces_the_catalog_and_is_logged()
    {
        var cache = CreateCache(TimeSpan.FromSeconds(30));
        await cache.GetCatalogAsync(provider, default);
        provider.Catalog = TestData.Catalog("v2");

        clock.Advance(TimeSpan.FromMinutes(1));
        var catalog = await cache.GetCatalogAsync(provider, default);

        Assert.Equal("v2", catalog.Version);
        var reloads = logs.Entries.Where(e => e.EventId.Id == 6005).ToList();
        Assert.Equal(2, reloads.Count);
        Assert.All(reloads, e => Assert.Equal(LogLevel.Debug, e.Level));
    }

    [Fact]
    public async Task Invalidate_makes_the_next_read_load_again()
    {
        var cache = CreateCache(TimeSpan.FromMinutes(10));
        await cache.GetCatalogAsync(provider, default);
        provider.Catalog = TestData.Catalog("v2");

        cache.Invalidate();
        var catalog = await cache.GetCatalogAsync(provider, default);

        Assert.Equal("v2", catalog.Version);
        Assert.Equal(2, provider.Loads);
    }

    [Fact]
    public async Task Zero_duration_loads_on_every_read()
    {
        var cache = CreateCache(TimeSpan.Zero);

        await cache.GetCatalogAsync(provider, default);
        await cache.GetCatalogAsync(provider, default);

        Assert.Equal(2, provider.Loads);
    }

    [Fact]
    public async Task A_save_through_the_in_memory_store_invalidates_the_cache()
    {
        var cache = CreateCache(TimeSpan.FromMinutes(10));
        var store = new InMemoryEntitlementCatalogStore(TestData.Catalog("v1"), cache);
        await cache.GetCatalogAsync(store, default);

        Assert.True(await store.SaveCatalogAsync(EntitlementCatalog.Empty, "v1"));
        var catalog = await cache.GetCatalogAsync(store, default);

        Assert.Empty(catalog.Products);
    }

    [Fact]
    public async Task A_load_that_started_before_Invalidate_is_not_kept()
    {
        var cache = CreateCache(TimeSpan.FromMinutes(10));
        var gate = new TaskCompletionSource();
        provider.Gate = gate.Task;

        var load = cache.GetCatalogAsync(provider, default).AsTask();
        cache.Invalidate();
        gate.SetResult();
        await load;
        provider.Gate = null;
        provider.Catalog = TestData.Catalog("v2");
        var catalog = await cache.GetCatalogAsync(provider, default);

        Assert.Equal("v2", catalog.Version);
    }

    [Fact]
    public void Rejects_null_arguments()
    {
        Assert.Throws<ArgumentNullException>(() => new EntitlementCatalogCache(null!, clock));
        Assert.Throws<ArgumentNullException>(() => new EntitlementCatalogCache(Options.Create(new EntitlementOptions()), null!));
    }

    private EntitlementCatalogCache CreateCache(TimeSpan duration) =>
        new(Options.Create(new EntitlementOptions { CatalogCacheDuration = duration }), clock, logs.CreateLogger("cache"));

    private sealed class CountingProvider(EntitlementCatalog catalog) : IEntitlementCatalogProvider
    {
        public EntitlementCatalog Catalog { get; set; } = catalog;

        public Task? Gate { get; set; }

        public int Loads { get; private set; }

        public async ValueTask<EntitlementCatalog> GetCatalogAsync(CancellationToken ct = default)
        {
            Loads++;
            var catalog = Catalog;
            if (Gate is not null)
            {
                await Gate;
            }

            return catalog;
        }
    }
}
