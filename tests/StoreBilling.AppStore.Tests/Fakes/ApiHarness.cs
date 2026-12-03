using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using StoreBilling.AppStore.Tests.TestPki;

namespace StoreBilling.AppStore.Tests.Fakes;

/// <summary>Builds an API client on a fake handler with generated credentials.</summary>
internal static class ApiHarness
{
    public static readonly DateTimeOffset Now = new(2025, 6, 2, 8, 0, 0, TimeSpan.Zero);

    public static AppStoreOptions Options(TestApiKey? key, Action<AppStoreOptions>? configure = null)
    {
        var options = new AppStoreOptions
        {
            BundleId = TestPayloads.BundleId,
            AppAppleId = TestPayloads.AppAppleId,
        };
        key?.Apply(options);
        configure?.Invoke(options);
        return options;
    }

    public static AppStoreServerApiClient Client(
        FakeHttpMessageHandler handler,
        AppStoreOptions options,
        TimeProvider? timeProvider = null) =>
        new(
            new HttpClient(handler),
            Microsoft.Extensions.Options.Options.Create(options),
            timeProvider ?? new FakeTimeProvider(Now),
            NullLogger<AppStoreServerApiClient>.Instance);
}
