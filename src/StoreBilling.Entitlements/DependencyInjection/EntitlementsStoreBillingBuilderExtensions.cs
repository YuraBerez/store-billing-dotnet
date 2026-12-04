using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace StoreBilling.Entitlements;

/// <summary>Registers the entitlements package.</summary>
public static class EntitlementsStoreBillingBuilderExtensions
{
    /// <summary>
    /// Registers <see cref="IEntitlementService"/> (scoped), <see cref="EntitlementCatalogCache"/>
    /// (singleton), <see cref="EntitlementOptions"/> (validated on start) and the in-code catalog as a
    /// read-only <see cref="IEntitlementCatalogProvider"/> when no other provider is registered. Select
    /// a store in the callback (for example <see cref="EntitlementsBuilder.UseInMemoryStore"/>), or
    /// register your own <see cref="IEntitlementStore"/>. Call it once.
    /// </summary>
    /// <param name="builder">The builder from <c>AddStoreBilling()</c>.</param>
    /// <param name="configure">Builds the catalog and selects the store.</param>
    /// <returns>The same builder.</returns>
    /// <exception cref="StoreConfigurationException">The in-code catalog is not valid.</exception>
    /// <exception cref="InvalidOperationException">The method was already called on this service collection.</exception>
    public static StoreBillingBuilder AddEntitlements(this StoreBillingBuilder builder, Action<EntitlementsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var services = builder.Services;
        if (services.Any(d => d.ServiceType == typeof(InCodeEntitlementCatalog)))
        {
            throw new InvalidOperationException("AddEntitlements can be called only once.");
        }

        services.AddOptions<EntitlementOptions>().ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<EntitlementOptions>, EntitlementOptionsValidator>());

        var entitlements = new EntitlementsBuilder(services);
        configure(entitlements);
        var catalog = entitlements.BuildCatalog();

        services.AddSingleton(new InCodeEntitlementCatalog(catalog));
        services.TryAddSingleton(provider => new EntitlementCatalogCache(
            provider.GetRequiredService<IOptions<EntitlementOptions>>(),
            provider.GetRequiredService<TimeProvider>(),
            LoggerFactory(provider).CreateLogger<EntitlementCatalogCache>()));
        services.TryAddSingleton<IEntitlementCatalogProvider>(new StaticCatalogProvider(catalog));
        services.TryAddScoped<IEntitlementService>(provider => new EntitlementService(
            provider.GetRequiredService<IEntitlementStore>(),
            provider.GetRequiredService<IEntitlementCatalogProvider>(),
            provider.GetRequiredService<EntitlementCatalogCache>(),
            provider.GetRequiredService<IOptions<EntitlementOptions>>(),
            provider.GetRequiredService<TimeProvider>(),
            LoggerFactory(provider).CreateLogger("StoreBilling.Entitlements.EntitlementService")));
        return builder;
    }

    private static ILoggerFactory LoggerFactory(IServiceProvider provider) =>
        provider.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
}
