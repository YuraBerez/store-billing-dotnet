using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StoreBilling.Paddle.DependencyInjection;

namespace StoreBilling.Paddle;

/// <summary>Registers the Paddle package.</summary>
public static class PaddleStoreBillingBuilderExtensions
{
    /// <summary>
    /// Adds the Paddle services: the options (validated on start), <see cref="PaddleWebhookVerifier"/> (singleton)
    /// and <see cref="IPaddleNotificationParser"/> (transient). Calling it twice adds no second registration.
    /// </summary>
    /// <param name="builder">The builder from <c>AddStoreBilling()</c>.</param>
    /// <param name="configure">Sets the <see cref="PaddleOptions"/>. Read the key and the secrets from a secret store.</param>
    /// <returns>The same builder.</returns>
    public static StoreBillingBuilder AddPaddle(this StoreBillingBuilder builder, Action<PaddleOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var services = builder.Services;
        services.AddOptions<PaddleOptions>().Configure(configure).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<PaddleOptions>, PaddleOptionsValidator>());
        services.TryAddSingleton<PaddleWebhookVerifier>();
        services.TryAddTransient<IPaddleNotificationParser, PaddleNotificationParser>();
        return builder;
    }
}
