using Microsoft.Extensions.DependencyInjection;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Service;

public class InMemoryLinkedGrantSubjectTests : LinkedGrantSubjectContract
{
    protected override Task<IServiceCollection> CreateServicesAsync()
    {
        var services = new ServiceCollection();
        services.AddStoreBilling().AddEntitlements(e => e.AddCatalog(TestData.Catalog()).UseInMemoryStore());
        return Task.FromResult<IServiceCollection>(services);
    }
}
