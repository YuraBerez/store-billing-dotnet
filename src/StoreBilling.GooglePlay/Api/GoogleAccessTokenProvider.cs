using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Responses;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.GooglePlay.Logging;

namespace StoreBilling.GooglePlay.Api;

/// <summary>
/// Gets OAuth access tokens for the service account in <see cref="GooglePlayOptions.ServiceAccountJson"/>.
/// <c>Google.Apis.Auth</c> caches the token and gets a new one before it expires. Register it as a
/// singleton, so all clients share the cache. The key and the token are never logged.
/// </summary>
internal sealed class GoogleAccessTokenProvider : IAccessTokenProvider
{
    /// <summary>The only OAuth scope of the Google Play Developer API.</summary>
    public const string Scope = "https://www.googleapis.com/auth/androidpublisher";

    private readonly Lazy<GoogleCredential> credential;
    private readonly ILogger logger;

    /// <param name="options">The options with the service account key.</param>
    /// <param name="httpClientFactory">The HTTP source for the token endpoint, or <see langword="null"/> for the Google default.</param>
    /// <param name="logger">The logger.</param>
    public GoogleAccessTokenProvider(IOptions<GooglePlayOptions> options, Google.Apis.Http.IHttpClientFactory? httpClientFactory, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        var json = options.Value.ServiceAccountJson;
        credential = new Lazy<GoogleCredential>(() => CreateCredential(json, httpClientFactory), LazyThreadSafetyMode.ExecutionAndPublication);
        this.logger = logger;
    }

    public async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        ITokenAccess access = credential.Value;
        try
        {
            return await access.GetAccessTokenForRequestAsync(null, ct).ConfigureAwait(false);
        }
        catch (TokenResponseException e)
        {
            var status = e.StatusCode is { } code ? (int)code : (int?)null;
            var transient = status is null or 408 or 429 or >= 500;
            GooglePlayLog.AccessTokenFailed(logger, status is null ? "token error" : "HTTP " + status.Value);
            throw new StoreApiException(
                Store.GooglePlay,
                "The Google OAuth token request failed.",
                transient,
                status,
                e.Error?.Error,
                inner: e);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException e)
        {
            GooglePlayLog.AccessTokenFailed(logger, "timeout");
            throw new StoreApiException(Store.GooglePlay, "The Google OAuth token request timed out.", isTransient: true, inner: e);
        }
        catch (Exception e) when (HostTimeout.Is(e))
        {
            GooglePlayLog.AccessTokenFailed(logger, "timeout");
            throw new StoreApiException(Store.GooglePlay, "The Google OAuth token request timed out.", isTransient: true, inner: e);
        }
        catch (HttpRequestException e)
        {
            GooglePlayLog.AccessTokenFailed(logger, e.InnerException is TimeoutException ? "timeout" : "network error");
            throw new StoreApiException(Store.GooglePlay, "The Google OAuth token request failed with a network error.", isTransient: true, inner: e);
        }
    }

    /// <summary>Reads a service account key. Throws <see cref="StoreConfigurationException"/> without the key content.</summary>
    internal static ServiceAccountCredential ReadServiceAccount(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new StoreConfigurationException("GooglePlayOptions.ServiceAccountJson must be set to call the Google Play Developer API.");
        }

        try
        {
            return CredentialFactory.FromJson<ServiceAccountCredential>(json);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException
            or NotSupportedException
            or Newtonsoft.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            throw new StoreConfigurationException("GooglePlayOptions.ServiceAccountJson is not a service account key.", e);
        }
    }

    private static GoogleCredential CreateCredential(string json, Google.Apis.Http.IHttpClientFactory? httpClientFactory)
    {
        var scoped = ReadServiceAccount(json).ToGoogleCredential().CreateScoped(Scope);
        return httpClientFactory is null ? scoped : scoped.CreateWithHttpClientFactory(httpClientFactory);
    }
}
