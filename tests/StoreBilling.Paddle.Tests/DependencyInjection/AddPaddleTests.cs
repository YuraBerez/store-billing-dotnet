using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.Paddle.Tests.Fakes;

namespace StoreBilling.Paddle.Tests.DependencyInjection;

public sealed class AddPaddleTests
{
    private static readonly string WebhookSecret = PaddleWebhook.NewSecret();

    // A synthetic key of the documented prefix; never real.
    private static readonly string Key = "pdl_sdbx_apikey_" + new string('a', 26) + "_" + new string('B', 22) + "_c1d";

    private static void Valid(PaddleOptions options)
    {
        options.Environment = StoreEnvironment.Sandbox;
        options.ApiKey = Key;
        options.WebhookSecrets.Add(WebhookSecret);
    }

    private static ServiceProvider Build(Action<PaddleOptions> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddStoreBilling().AddPaddle(configure);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Container_builds_and_resolves_every_service()
    {
        using var provider = Build(Valid);

        provider.GetRequiredService<IStartupValidator>().Validate();
        Assert.IsType<CompositeSubscriptionVerifier>(provider.GetRequiredService<ISubscriptionVerifier>());
        Assert.IsType<PaddleVerifier>(Assert.Single(provider.GetServices<IStoreVerifier>()));
        Assert.IsType<PaddleVerifier>(provider.GetRequiredKeyedService<IStoreVerifier>(Store.Paddle));
        Assert.IsType<PaddleNotificationParser>(provider.GetRequiredService<IPaddleNotificationParser>());
        Assert.NotNull(provider.GetRequiredService<PaddleWebhookVerifier>());
        Assert.NotNull(provider.GetRequiredService<PaddleApiClient>());
    }

    [Fact]
    public void Lifetimes()
    {
        using var provider = Build(Valid);

        Assert.Same(provider.GetRequiredService<PaddleWebhookVerifier>(), provider.GetRequiredService<PaddleWebhookVerifier>());
        Assert.NotSame(provider.GetRequiredService<IPaddleNotificationParser>(), provider.GetRequiredService<IPaddleNotificationParser>());
        Assert.NotSame(provider.GetRequiredService<PaddleVerifier>(), provider.GetRequiredService<PaddleVerifier>());
        Assert.NotSame(provider.GetRequiredService<PaddleApiClient>(), provider.GetRequiredService<PaddleApiClient>());
    }

    [Fact]
    public void Calling_add_twice_registers_one_validator()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddStoreBilling().AddPaddle(Valid).AddPaddle(Valid);
        using var provider = services.BuildServiceProvider();

        Assert.Single(provider.GetServices<IValidateOptions<PaddleOptions>>());
        Assert.Single(provider.GetServices<IStoreVerifier>());
    }

    [Fact]
    public void Invalid_options_fail_on_start_without_the_key_in_the_message()
    {
        using var provider = Build(o =>
        {
            o.Environment = StoreEnvironment.Production; // a sandbox key with a production environment
            o.ApiKey = Key;
            o.WebhookSecrets.Add(WebhookSecret);
        });

        var e = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());

        Assert.DoesNotContain(Key, e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(WebhookSecret, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Null_arguments_throw()
    {
        var services = new ServiceCollection();
        var builder = services.AddStoreBilling();

        Assert.Throws<ArgumentNullException>(() => builder.AddPaddle(null!));
        Assert.Throws<ArgumentNullException>(() => PaddleStoreBillingBuilderExtensions.AddPaddle(null!, Valid));
    }

    [Fact]
    public void Http_client_configuration_callback_is_applied()
    {
        var configured = false;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddStoreBilling().AddPaddle(Valid, _ => configured = true);

        Assert.True(configured);
    }

    [Fact]
    public async Task A_request_through_the_container_logs_no_key_and_no_authorization_header()
    {
        var logs = new CapturingLoggerProvider();
        var handler = FakePaddleHandler.Routes((("/subscriptions/" + PaddleApi.SubscriptionId), PaddleApi.Data(PaddleApi.Subscription())));
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        services.AddStoreBilling().AddPaddle(Valid, http => http.ConfigurePrimaryHttpMessageHandler(() => handler));
        await using var provider = services.BuildServiceProvider();

        await provider.GetRequiredService<PaddleVerifier>().VerifySubscriptionAsync(new PurchaseProof(Store.Paddle, "", PaddleApi.SubscriptionId));

        Assert.Equal("Bearer " + PaddleApi.SandboxKey, Assert.Single(handler.Requests).Headers["Authorization"]); // the key was sent
        Assert.Contains(logs.Messages, m => m.Contains("GetSubscription", StringComparison.Ordinal)); // the pipeline logs reach the provider
        Assert.All(logs.Messages, m =>
        {
            Assert.DoesNotContain(PaddleApi.SandboxKey, m, StringComparison.Ordinal);
            Assert.DoesNotContain("Authorization", m, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Bearer", m, StringComparison.OrdinalIgnoreCase);
        });
        // The factory's own HTTP logs are removed: none of its categories logs.
        Assert.DoesNotContain(logs.Categories, c => c.StartsWith("System.Net.Http.HttpClient", StringComparison.Ordinal));
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly List<(string Category, string Message)> entries = [];

        public IEnumerable<string> Messages => entries.Select(e => e.Message);

        public IEnumerable<string> Categories => entries.Select(e => e.Category);

        public ILogger CreateLogger(string categoryName) => new Capture(categoryName, entries);

        public void Dispose()
        {
        }

        private sealed class Capture(string category, List<(string Category, string Message)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (entries)
                {
                    entries.Add((category, formatter(state, exception)));
                }
            }
        }
    }

    [Fact]
    public async Task Composite_verifier_dispatches_a_paddle_proof()
    {
        var handler = FakePaddleHandler.Routes((("/subscriptions/" + PaddleApi.SubscriptionId), PaddleApi.Data(PaddleApi.Subscription())));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddStoreBilling().AddPaddle(Valid, http => http.ConfigurePrimaryHttpMessageHandler(() => handler));
        await using var provider = services.BuildServiceProvider();

        var snapshot = await provider.GetRequiredService<ISubscriptionVerifier>()
            .VerifySubscriptionAsync(new PurchaseProof(Store.Paddle, "", PaddleApi.SubscriptionId));

        Assert.Equal(PaddleApi.SubscriptionId, snapshot.SubscriptionId);
        Assert.Equal("sandbox-api.paddle.com", Assert.Single(handler.Requests).Uri.Host);
    }

    [Fact]
    public void End_to_end_parse_through_the_container()
    {
        using var provider = Build(Valid);
        var body = PaddleWebhook.Event("subscription.activated");

        var notification = provider.GetRequiredService<IPaddleNotificationParser>().Parse(body, PaddleWebhook.Header(WebhookSecret, body, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));

        Assert.Equal(NotificationKind.SubscriptionPurchased, notification.Kind);
        Assert.Equal(Store.Paddle, notification.Store);
    }
}
