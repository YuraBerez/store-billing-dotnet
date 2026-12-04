using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.AppStore.Api;
using StoreBilling.AppStore.DependencyInjection;

namespace StoreBilling.AppStore;

/// <summary>Registers the App Store package.</summary>
public static class AppStoreStoreBillingBuilderExtensions
{
    /// <summary>The default <see cref="HttpClient.Timeout"/> of the App Store Server API client.</summary>
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Registers the App Store services: <see cref="AppStoreOptions"/> (validated on start),
    /// <see cref="SignedDataVerifier"/>, the typed client <see cref="AppStoreServerApiClient"/>,
    /// <see cref="AppStoreVerifier"/> as <see cref="IStoreVerifier"/> and as a keyed service with
    /// the key <see cref="Store.AppStore"/>, <see cref="IAppStoreNotificationParser"/> and <see cref="AppStoreNotificationHistory"/>.
    /// </summary>
    /// <param name="builder">The builder from <c>AddStoreBilling()</c>.</param>
    /// <param name="configure">Sets the options.</param>
    /// <param name="configureHttpClient">
    /// Changes the HTTP client of the API client, for example to add a resilience handler. The
    /// default timeout is 30 seconds. The library does not retry. The HTTP client logs no header
    /// value, so the <c>Authorization</c> token never reaches the logs.
    /// </param>
    /// <returns>The same builder, so you can add another store.</returns>
    public static StoreBillingBuilder AddAppStore(
        this StoreBillingBuilder builder,
        Action<AppStoreOptions> configure,
        Action<IHttpClientBuilder>? configureHttpClient = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var services = builder.Services;
        services.AddOptions<AppStoreOptions>().Configure(configure).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AppStoreOptions>, AppStoreOptionsValidator>());

        services.TryAddSingleton<SignedDataVerifier>();
        services.TryAddSingleton<AppStoreTokenGenerator>();
        services.TryAddSingleton<IAppStoreNotificationParser, AppStoreNotificationParser>();
        services.TryAddTransient<AppStoreNotificationHistory>();

        var httpClientBuilder = services
            .AddHttpClient<AppStoreServerApiClient, AppStoreServerApiClient>((httpClient, provider) => new AppStoreServerApiClient(
                httpClient,
                provider.GetRequiredService<AppStoreTokenGenerator>(),
                provider.GetRequiredService<IOptions<AppStoreOptions>>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<ILogger<AppStoreServerApiClient>>()))
            .ConfigureHttpClient(httpClient => httpClient.Timeout = DefaultTimeout)
            .RedactLoggedHeaders(_ => true);
        configureHttpClient?.Invoke(httpClientBuilder);

        services.TryAddTransient<AppStoreVerifier>();
        services.TryAddEnumerable(ServiceDescriptor.Transient<IStoreVerifier, AppStoreVerifier>());
        services.TryAddKeyedTransient<IStoreVerifier, AppStoreVerifier>(Store.AppStore);
        return builder;
    }
}
