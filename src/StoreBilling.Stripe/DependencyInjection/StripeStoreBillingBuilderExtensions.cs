using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StoreBilling.Stripe.DependencyInjection;

namespace StoreBilling.Stripe;

/// <summary>Registers the Stripe package.</summary>
public static class StripeStoreBillingBuilderExtensions
{
    /// <summary>The default <see cref="HttpClient.Timeout"/> of the Stripe API client.</summary>
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Registers the Stripe services: <see cref="StripeOptions"/> (validated on start),
    /// <see cref="StripeWebhookVerifier"/> (singleton), the typed client <see cref="StripeApiClient"/>,
    /// <see cref="IStripeNotificationParser"/>, and <see cref="StripeVerifier"/> as itself, as
    /// <see cref="IStoreVerifier"/> and as a keyed service with the key <see cref="Store.Stripe"/>.
    /// A second call adds no second registration.
    /// </summary>
    /// <param name="builder">The builder from <c>AddStoreBilling()</c>.</param>
    /// <param name="configure">Sets the options.</param>
    /// <param name="configureHttpClient">
    /// Changes the HTTP client of the API client, for example to add a resilience handler. The
    /// default timeout is 30 seconds. The library does not retry; every request is a GET, so a retry is
    /// safe. The default HTTP client loggers are removed and every header is redacted, because the
    /// request URI holds object IDs and filters and the <c>Authorization</c> header holds the key; the
    /// client writes its own events without them. If you add a logger here, it must not log the URI or
    /// the headers.
    /// </param>
    /// <returns>The same builder, so you can add another store.</returns>
    public static StoreBillingBuilder AddStripe(
        this StoreBillingBuilder builder,
        Action<StripeOptions> configure,
        Action<IHttpClientBuilder>? configureHttpClient = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var services = builder.Services;
        services.AddOptions<StripeOptions>().Configure(configure).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<StripeOptions>, StripeOptionsValidator>());
        services.TryAddSingleton<StripeWebhookVerifier>();

        var httpClientBuilder = services
            .AddHttpClient<StripeApiClient>()
            .ConfigureHttpClient(httpClient => httpClient.Timeout = DefaultTimeout)
            .RedactLoggedHeaders(_ => true)
            .RemoveAllLoggers();
        configureHttpClient?.Invoke(httpClientBuilder);

        services.TryAddTransient<IStripeNotificationParser, StripeNotificationParser>();
        services.TryAddTransient<StripeVerifier>();
        services.TryAddEnumerable(ServiceDescriptor.Transient<IStoreVerifier, StripeVerifier>());
        services.TryAddKeyedTransient<IStoreVerifier, StripeVerifier>(Store.Stripe);
        return builder;
    }
}
