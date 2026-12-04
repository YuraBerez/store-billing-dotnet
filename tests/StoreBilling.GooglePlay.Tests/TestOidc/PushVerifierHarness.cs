using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StoreBilling.GooglePlay.Http;
using StoreBilling.GooglePlay.Tests.Fakes;

namespace StoreBilling.GooglePlay.Tests.TestOidc;

/// <summary>
/// Builds a <see cref="PushTokenVerifier"/> that reads the signing keys from a unique URL per test
/// through the named client <c>StoreBilling.GooglePlay.Auth</c>. The unique URL keeps the static key
/// cache of Google.Apis.Auth from mixing tests.
/// </summary>
internal sealed class PushVerifierHarness : IDisposable
{
    private readonly ServiceProvider services;

    public PushVerifierHarness(Action<GooglePlayOptions>? configure = null, TimeSpan? timeout = null)
    {
        CertificatesUrl = UniqueUrl();
        Options = new GooglePlayOptions
        {
            PackageName = PushClaims.PackageName,
            PushAudience = PushClaims.Audience,
            PushServiceAccountEmail = PushClaims.Email,
            PushCertificatesUrl = CertificatesUrl,
        };
        configure?.Invoke(Options);

        var collection = new ServiceCollection();
        collection.AddHttpClient(GoogleHttpClientFactoryAdapter.ClientName).ConfigurePrimaryHttpMessageHandler(() => Handler);
        services = collection.BuildServiceProvider();
        HandlerFactory = services.GetRequiredService<IHttpMessageHandlerFactory>();

        Verifier = timeout is { } limit
            ? new PushTokenVerifier(Microsoft.Extensions.Options.Options.Create(Options), new GoogleHttpClientFactoryAdapter(HandlerFactory, limit), Logger)
            : new PushTokenVerifier(Microsoft.Extensions.Options.Options.Create(Options), HandlerFactory, Logger);
    }

    public Uri CertificatesUrl { get; }

    public GooglePlayOptions Options { get; }

    public JwksHandler Handler { get; } = new();

    public IHttpMessageHandlerFactory HandlerFactory { get; }

    public ListLogger<PushTokenVerifier> Logger { get; } = new();

    public PushTokenVerifier Verifier { get; }

    public static Uri UniqueUrl() => new($"https://certs.test/{Guid.NewGuid():N}");

    /// <summary>A second verifier on the same handler factory, with another key URL.</summary>
    public PushTokenVerifier CreateVerifier(Uri certificatesUrl)
    {
        var options = new GooglePlayOptions
        {
            PackageName = Options.PackageName,
            PushAudience = Options.PushAudience,
            PushServiceAccountEmail = Options.PushServiceAccountEmail,
            PushCertificatesUrl = certificatesUrl,
        };
        return new PushTokenVerifier(Microsoft.Extensions.Options.Options.Create(options), HandlerFactory, Logger);
    }

    public void Dispose()
    {
        services.Dispose();
        Handler.Dispose();
    }
}
