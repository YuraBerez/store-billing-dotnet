using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace StoreBilling;

/// <summary>Registers StoreBilling in a service collection.</summary>
public static class StoreBillingServiceCollectionExtensions
{
    /// <summary>
    /// Registers the store-neutral services: <see cref="TimeProvider.System"/> (if no
    /// <see cref="TimeProvider"/> is registered) and <see cref="ISubscriptionVerifier"/> as a
    /// <see cref="CompositeSubscriptionVerifier"/> over all registered <see cref="IStoreVerifier"/>
    /// services. Add the stores on the returned builder. You can call this method more than once.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The builder for the store packages.</returns>
    public static StoreBillingBuilder AddStoreBilling(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddTransient<ISubscriptionVerifier>(
            provider => new CompositeSubscriptionVerifier(provider.GetServices<IStoreVerifier>()));
        return new StoreBillingBuilder(services);
    }
}
