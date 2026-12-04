using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.GooglePlay.Api;
using StoreBilling.GooglePlay.DependencyInjection;
using StoreBilling.GooglePlay.Http;

namespace StoreBilling.GooglePlay;

/// <summary>Registers the Google Play package.</summary>
public static class GooglePlayStoreBillingBuilderExtensions
{
    /// <summary>The default <see cref="HttpClient.Timeout"/> of the Google Play Developer API client.</summary>
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Registers the Google Play services: <see cref="GooglePlayOptions"/> (validated on start),
    /// <see cref="PushTokenVerifier"/>, the typed client <see cref="PlayDeveloperApiClient"/>,
    /// <see cref="GooglePlayVerifier"/> as itself, as <see cref="IStoreVerifier"/> and as a keyed
    /// service with the key <see cref="Store.GooglePlay"/>, and <see cref="IGooglePlayNotificationParser"/>.
    /// </summary>
    /// <param name="builder">The builder from <c>AddStoreBilling()</c>.</param>
    /// <param name="configure">Sets the options.</param>
    /// <param name="configureHttpClient">
    /// Changes the HTTP client of the API client, for example to add a resilience handler. The
    /// default timeout is 30 seconds. The library does not retry. The default HTTP client loggers are
    /// removed, because they write the request URI and the purchase token is part of it; the client
    /// writes its own events without the token. If you add a logger here, it must not log the URI.
    /// Requests for Google signing keys and OAuth
    /// tokens use the named client <c>StoreBilling.GooglePlay.Auth</c> (30-second timeout, a single try).
    /// </param>
    /// <returns>The same builder, so you can add another store.</returns>
    public static StoreBillingBuilder AddGooglePlay(
        this StoreBillingBuilder builder,
        Action<GooglePlayOptions> configure,
        Action<IHttpClientBuilder>? configureHttpClient = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var services = builder.Services;
        services.AddOptions<GooglePlayOptions>().Configure(configure).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<GooglePlayOptions>, GooglePlayOptionsValidator>());

        // The default HTTP client loggers write the request URI, and a purchase token is a path segment.
        // The clients write their own log events without it.
        services.AddHttpClient(GoogleHttpClientFactoryAdapter.ClientName)
            .ConfigureHttpClient(httpClient => httpClient.Timeout = GoogleHttpClientFactoryAdapter.DefaultTimeout)
            .RedactLoggedHeaders(_ => true)
            .RemoveAllLoggers();
        services.TryAddSingleton<IAccessTokenProvider>(provider => new GoogleAccessTokenProvider(
            provider.GetRequiredService<IOptions<GooglePlayOptions>>(),
            new GoogleHttpClientFactoryAdapter(provider.GetRequiredService<IHttpMessageHandlerFactory>()),
            provider.GetRequiredService<ILogger<PlayDeveloperApiClient>>()));
        services.TryAddSingleton<PushTokenVerifier>();

        var httpClientBuilder = services
            .AddHttpClient<PlayDeveloperApiClient, PlayDeveloperApiClient>((httpClient, provider) => new PlayDeveloperApiClient(
                httpClient,
                provider.GetRequiredService<IAccessTokenProvider>(),
                provider.GetRequiredService<IOptions<GooglePlayOptions>>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<ILogger<PlayDeveloperApiClient>>()))
            .ConfigureHttpClient(httpClient => httpClient.Timeout = DefaultTimeout)
            .RedactLoggedHeaders(_ => true)
            .RemoveAllLoggers();
        configureHttpClient?.Invoke(httpClientBuilder);

        services.TryAddTransient<IGooglePlayNotificationParser, GooglePlayNotificationParser>();
        services.TryAddTransient<GooglePlayVerifier>();
        services.TryAddEnumerable(ServiceDescriptor.Transient<IStoreVerifier, GooglePlayVerifier>());
        services.TryAddKeyedTransient<IStoreVerifier, GooglePlayVerifier>(Store.GooglePlay);
        return builder;
    }
}
