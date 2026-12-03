using Microsoft.Extensions.DependencyInjection;

namespace StoreBilling;

/// <summary>
/// Adds store packages to a service collection. Get it from
/// <see cref="StoreBillingServiceCollectionExtensions.AddStoreBilling(IServiceCollection)"/>.
/// </summary>
public sealed class StoreBillingBuilder
{
    internal StoreBillingBuilder(IServiceCollection services)
    {
        Services = services;
    }

    /// <summary>The service collection the store packages register in.</summary>
    public IServiceCollection Services { get; }
}
