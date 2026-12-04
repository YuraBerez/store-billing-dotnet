using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using StoreBilling.Stripe.Tests.Fakes;
using static StoreBilling.Stripe.Tests.Fakes.StripeApi;

namespace StoreBilling.Stripe.Tests.DependencyInjection;

public sealed class AddStripeTests
{
    private static readonly string WebhookSecret = StripeWebhook.NewSecret();

    private static void Valid(StripeOptions options)
    {
        options.SecretKey = TestKey;
        options.WebhookSecrets.Add(WebhookSecret);
    }

    private static ServiceProvider Build(Action<StripeOptions> configure, Action<IHttpClientBuilder>? http = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddStoreBilling().AddStripe(configure, http);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Container_builds_and_resolves_every_service()
    {
        using var provider = Build(Valid);

        provider.GetRequiredService<IStartupValidator>().Validate();
        Assert.IsType<CompositeSubscriptionVerifier>(provider.GetRequiredService<ISubscriptionVerifier>());
        Assert.IsType<StripeVerifier>(Assert.Single(provider.GetServices<IStoreVerifier>()));
        Assert.IsType<StripeVerifier>(provider.GetRequiredKeyedService<IStoreVerifier>(Store.Stripe));
        Assert.IsType<StripeNotificationParser>(provider.GetRequiredService<IStripeNotificationParser>());
        Assert.NotNull(provider.GetRequiredService<StripeApiClient>());
    }

    [Fact]
    public void Lifetimes()
    {
        using var provider = Build(Valid);

        Assert.Same(provider.GetRequiredService<StripeWebhookVerifier>(), provider.GetRequiredService<StripeWebhookVerifier>());
        Assert.NotSame(provider.GetRequiredService<StripeVerifier>(), provider.GetRequiredService<StripeVerifier>());
        Assert.NotSame(provider.GetRequiredService<StripeApiClient>(), provider.GetRequiredService<StripeApiClient>());
    }

    [Fact]
    public void Calling_add_twice_registers_one_verifier()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddStoreBilling().AddStripe(Valid).AddStripe(Valid);
        using var provider = services.BuildServiceProvider();

        Assert.Single(provider.GetServices<IStoreVerifier>());
        Assert.Single(provider.GetServices<IValidateOptions<StripeOptions>>());
    }

    [Fact]
    public void Invalid_options_fail_on_start_without_the_key_in_the_message()
    {
        const string publishable = "pk_test_000000000000000000000000";
        using var provider = Build(o =>
        {
            o.SecretKey = publishable;
            o.WebhookSecrets.Add(WebhookSecret);
        });

        var e = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());

        Assert.Contains("publishable key", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(publishable, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Http_client_has_a_30_second_timeout_that_the_host_can_change()
    {
        using var defaults = Build(Valid);
        using var changed = Build(Valid, http => http.ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(5)));

        Assert.Equal(TimeSpan.FromSeconds(30), HttpClientOf(defaults).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(5), HttpClientOf(changed).Timeout);
    }

    [Fact]
    public async Task Verifier_from_the_container_calls_the_api_through_the_configured_handler()
    {
        var handler = FakeStripeHandler.Routes(("/v1/subscriptions/", Subscription(metadata: Metadata(MetadataToken))));
        using var provider = Build(Valid, http => http.ConfigurePrimaryHttpMessageHandler(() => handler));

        var snapshot = await provider.GetRequiredKeyedService<IStoreVerifier>(Store.Stripe)
            .VerifySubscriptionAsync(new PurchaseProof(Store.Stripe, "", SubscriptionId));

        Assert.Equal(MetadataToken, snapshot.AccountToken);
        Assert.Equal("Bearer " + TestKey, Assert.Single(handler.Requests).Headers["Authorization"]);
    }

    [Fact]
    public void Default_http_loggers_are_removed()
    {
        using var provider = Build(Valid);
        var options = provider.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>().Get(nameof(StripeApiClient));

        Assert.True(options.ShouldRedactHeaderValue("Authorization"));
    }

    private static HttpClient HttpClientOf(ServiceProvider provider) =>
        provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(StripeApiClient));
}
