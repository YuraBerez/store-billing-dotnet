using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StoreBilling.Paddle.DependencyInjection;

namespace StoreBilling.Paddle;

/// <summary>Registers the Paddle package.</summary>
public static class PaddleStoreBillingBuilderExtensions
{
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Adds the Paddle services: the options (validated on start), <see cref="PaddleWebhookVerifier"/> (singleton),
    /// <see cref="PaddleApiClient"/> (a typed <c>HttpClient</c> with a 30-second timeout, no logging of headers),
    /// <see cref="PaddleVerifier"/> (also as <see cref="IStoreVerifier"/> and keyed by <see cref="Store.Paddle"/>, so
    /// <c>CompositeSubscriptionVerifier</c> dispatches Paddle proofs) and <see cref="IPaddleNotificationParser"/>
    /// (transient). Calling it twice adds no second registration.
    /// </summary>
    /// <param name="builder">The builder from <c>AddStoreBilling()</c>.</param>
    /// <param name="configure">Sets the <see cref="PaddleOptions"/>. Read the key and the secrets from a secret store.</param>
    /// <param name="configureHttpClient">Adds handlers to the Paddle <c>HttpClient</c>, for example a resilience handler. The client does not retry by itself.</param>
    /// <returns>The same builder.</returns>
    public static StoreBillingBuilder AddPaddle(
        this StoreBillingBuilder builder,
        Action<PaddleOptions> configure,
        Action<IHttpClientBuilder>? configureHttpClient = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var services = builder.Services;
        services.AddOptions<PaddleOptions>().Configure(configure).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<PaddleOptions>, PaddleOptionsValidator>());
        services.TryAddSingleton<PaddleWebhookVerifier>();
        var httpClientBuilder = services
            .AddHttpClient<PaddleApiClient>()
            .ConfigureHttpClient(httpClient => httpClient.Timeout = DefaultTimeout)
            .RedactLoggedHeaders(_ => true)
            .RemoveAllLoggers();
        configureHttpClient?.Invoke(httpClientBuilder);
        services.TryAddTransient<IPaddleNotificationParser, PaddleNotificationParser>();
        services.TryAddTransient<PaddleVerifier>();
        services.TryAddEnumerable(ServiceDescriptor.Transient<IStoreVerifier, PaddleVerifier>());
        services.TryAddKeyedTransient<IStoreVerifier, PaddleVerifier>(Store.Paddle);
        return builder;
    }
}
