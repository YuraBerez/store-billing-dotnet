using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.AppStore.Api;
using StoreBilling.AppStore.Tests.Fakes;
using StoreBilling.AppStore.Tests.TestPki;

namespace StoreBilling.AppStore.Tests.DependencyInjection;

public sealed class AddAppStoreTests : IDisposable
{
    private readonly TestApiKey key = new();

    public void Dispose() => key.Dispose();

    [Fact]
    public void Container_builds_and_resolves_every_service()
    {
        using var provider = Build(Valid);

        Assert.IsType<CompositeSubscriptionVerifier>(provider.GetRequiredService<ISubscriptionVerifier>());
        Assert.IsType<AppStoreVerifier>(Assert.Single(provider.GetServices<IStoreVerifier>()));
        Assert.IsType<AppStoreVerifier>(provider.GetRequiredKeyedService<IStoreVerifier>(Store.AppStore));
        Assert.IsType<AppStoreNotificationParser>(provider.GetRequiredService<IAppStoreNotificationParser>());
        Assert.NotNull(provider.GetRequiredService<SignedDataVerifier>());
        Assert.NotNull(provider.GetRequiredService<AppStoreServerApiClient>());
        Assert.NotNull(provider.GetRequiredService<AppStoreNotificationHistory>());
    }

    [Fact]
    public void Lifetimes_share_the_key_but_not_the_client()
    {
        using var provider = Build(Valid);

        var first = provider.GetRequiredService<AppStoreServerApiClient>();
        var second = provider.GetRequiredService<AppStoreServerApiClient>();

        Assert.NotSame(first, second);
        Assert.Same(first.TokenGenerator, second.TokenGenerator);
        Assert.Same(provider.GetRequiredService<AppStoreTokenGenerator>(), first.TokenGenerator);
        Assert.NotSame(provider.GetRequiredService<AppStoreVerifier>(), provider.GetRequiredService<AppStoreVerifier>());
        Assert.Same(provider.GetRequiredService<SignedDataVerifier>(), provider.GetRequiredService<SignedDataVerifier>());
        Assert.Same(provider.GetRequiredService<IAppStoreNotificationParser>(), provider.GetRequiredService<IAppStoreNotificationParser>());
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
    public void Calling_add_twice_registers_one_verifier()
    {
        var services = new ServiceCollection();
        services.AddStoreBilling().AddAppStore(Valid).AddAppStore(Valid);
        using var provider = services.BuildServiceProvider();

        Assert.Single(provider.GetServices<IStoreVerifier>());
    }

    [Fact]
    public void Valid_options_pass_start_validation()
    {
        using var provider = Build(Valid);

        provider.GetRequiredService<IStartupValidator>().Validate();
    }

    [Fact]
    public async Task No_credentials_builds_and_an_api_call_needs_configuration()
    {
        using var provider = Build(o => o.BundleId = TestPayloads.BundleId, accepted: StoreEnvironments.Sandbox);
        provider.GetRequiredService<IStartupValidator>().Validate();

        var client = provider.GetRequiredService<AppStoreServerApiClient>();

        await Assert.ThrowsAsync<StoreConfigurationException>(() => client.GetTransactionInfoAsync(StoreEnvironment.Sandbox, "1"));
    }

    public static TheoryData<string, Action<AppStoreOptions>> InvalidOptions() => new()
    {
        { "BundleId", o => o.BundleId = "" },
        { "AppAppleId", o => o.AppAppleId = null },
        { "credentials", o => o.PrivateKeyPem = "" },
        { "credentials", o => o.IssuerId = "" },
        { "PrivateKeyPem", o => o.PrivateKeyPem = "-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----" },
        { "PrivateKeyPem", o => o.PrivateKeyPem = P384Pem() },
        { "AcceptedEnvironments", o => o.AcceptedEnvironments = StoreEnvironments.None },
        { "OnlineCheckTimeout", o => o.OnlineCheckTimeout = TimeSpan.Zero },
        { "BaseUrl", o => o.SandboxBaseUrl = new Uri("relative", UriKind.Relative) },
        { "https", o => o.ProductionBaseUrl = new Uri("http://api.storekit.apple.com") },
        { "https", o => o.SandboxBaseUrl = new Uri("ftp://example.com") },
    };

    [Theory]
    [MemberData(nameof(InvalidOptions))]
    public void Invalid_options_fail_start_validation(string expected, Action<AppStoreOptions> change)
    {
        using var provider = Build(o =>
        {
            Valid(o);
            change(o);
        });

        var e = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());

        Assert.Contains(expected, e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("BEGIN", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Http_logging_at_trace_never_writes_the_token()
    {
        var logs = new CapturingLoggerProvider();
        var handler = FakeHttpMessageHandler.Json(System.Net.HttpStatusCode.OK, """{"testNotificationToken":"test-token-1"}""");
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddStoreBilling().AddAppStore(
            o =>
            {
                o.AcceptedEnvironments = StoreEnvironments.Sandbox;
                Valid(o);
            },
            http => http.ConfigurePrimaryHttpMessageHandler(() => handler));
        using var provider = services.BuildServiceProvider();

        await provider.GetRequiredService<AppStoreServerApiClient>().RequestTestNotificationAsync(StoreEnvironment.Sandbox);

        var token = Assert.Single(handler.Requests).Authorization?["Bearer ".Length..];
        Assert.False(string.IsNullOrEmpty(token));
        Assert.Contains(logs.Messages, m => m.Contains("Authorization", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, m => m.Contains(token, StringComparison.Ordinal));
    }

    [Fact]
    public void Sandbox_only_does_not_need_the_app_apple_id()
    {
        using var provider = Build(o =>
        {
            Valid(o);
            o.AppAppleId = null;
        }, accepted: StoreEnvironments.Sandbox);

        provider.GetRequiredService<IStartupValidator>().Validate();
    }

    [Fact]
    public void Arguments_are_checked()
    {
        var builder = new ServiceCollection().AddStoreBilling();

        Assert.Throws<ArgumentNullException>(() => builder.AddAppStore(null!));
        Assert.Throws<ArgumentNullException>(() => AppStoreStoreBillingBuilderExtensions.AddAppStore(null!, Valid));
    }

    private static string P384Pem()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        return p384.ExportPkcs8PrivateKeyPem();
    }

    private static HttpClient HttpClientOf(ServiceProvider provider)
    {
        var client = provider.GetRequiredService<AppStoreServerApiClient>();
        var field = typeof(AppStoreServerApiClient).GetField("httpClient", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        return Assert.IsType<HttpClient>(field?.GetValue(client));
    }

    private void Valid(AppStoreOptions options)
    {
        options.BundleId = TestPayloads.BundleId;
        options.AppAppleId = TestPayloads.AppAppleId;
        key.Apply(options);
    }

    private static ServiceProvider Build(
        Action<AppStoreOptions> configure,
        Action<IHttpClientBuilder>? http = null,
        StoreEnvironments accepted = StoreEnvironments.Production | StoreEnvironments.Sandbox)
    {
        var services = new ServiceCollection();
        services.AddStoreBilling().AddAppStore(
            o =>
            {
                o.AcceptedEnvironments = accepted;
                configure(o);
            },
            http);
        return services.BuildServiceProvider();
    }
}

internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> messages = new();

    public IReadOnlyCollection<string> Messages => messages;

    public ILogger CreateLogger(string categoryName) => new Capture(messages);

    public void Dispose()
    {
    }

    private sealed class Capture(System.Collections.Concurrent.ConcurrentQueue<string> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            sink.Enqueue(formatter(state, exception));
    }
}
