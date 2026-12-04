using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace StoreBilling.Entitlements.Tests.Fakes;

/// <summary>An entitlement service over in-memory stores, a fake clock at T0 + 1 day and a list logger.</summary>
internal sealed class ServiceHarness
{
    public ServiceHarness(
        EntitlementCatalog? catalog = null,
        IEntitlementStore? store = null,
        TimeSpan? cacheDuration = null,
        Action<EntitlementOptions>? configure = null)
    {
        Options = new EntitlementOptions { CatalogCacheDuration = cacheDuration ?? TimeSpan.FromSeconds(30) };
        configure?.Invoke(Options);
        Store = store ?? new InMemoryEntitlementStore();
        Cache = new EntitlementCatalogCache(Microsoft.Extensions.Options.Options.Create(Options), Clock, Logs.CreateLogger("cache"));
        Catalogs = new InMemoryEntitlementCatalogStore(catalog ?? TestData.Catalog(), Cache);
        Service = new EntitlementService(Store, Catalogs, Cache, Microsoft.Extensions.Options.Options.Create(Options), Clock, Logs.CreateLogger("service"));
    }

    public FakeTimeProvider Clock { get; } = new(TestData.T0.AddDays(1));

    public ListLoggerFactory Logs { get; } = new();

    public EntitlementOptions Options { get; }

    public IEntitlementStore Store { get; }

    public EntitlementCatalogCache Cache { get; }

    public InMemoryEntitlementCatalogStore Catalogs { get; }

    public IEntitlementService Service { get; }
}
