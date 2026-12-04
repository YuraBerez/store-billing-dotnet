using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace StoreBilling.GooglePlay.Tests.Fakes;

/// <summary>Builds API clients, verifiers and parsers on a fake handler and a fake token provider.</summary>
internal static class ApiHarness
{
    public const string PackageName = "com.example.app";
    public const string Token = "test-token-0001";
    public const string ApiRoot = "https://androidpublisher.googleapis.com/androidpublisher/v3/applications/com.example.app/";

    public static readonly DateTimeOffset Now = new(2026, 3, 10, 8, 0, 0, TimeSpan.Zero);

    public static GooglePlayOptions Options(Action<GooglePlayOptions>? configure = null)
    {
        var options = new GooglePlayOptions { PackageName = PackageName };
        configure?.Invoke(options);
        return options;
    }

    public static PlayDeveloperApiClient Client(
        HttpMessageHandler handler,
        GooglePlayOptions? options = null,
        FakeAccessTokenProvider? tokenProvider = null,
        TimeProvider? timeProvider = null,
        ILogger? logger = null,
        TimeSpan? timeout = null)
    {
        var httpClient = new HttpClient(handler);
        if (timeout is { } limit)
        {
            httpClient.Timeout = limit;
        }

        return new PlayDeveloperApiClient(
            httpClient,
            tokenProvider ?? new FakeAccessTokenProvider(),
            Microsoft.Extensions.Options.Options.Create(options ?? Options()),
            timeProvider ?? new FakeTimeProvider(Now),
            logger ?? new ListLogger<PlayDeveloperApiClient>());
    }
}
