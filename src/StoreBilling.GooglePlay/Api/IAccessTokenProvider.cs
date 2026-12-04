namespace StoreBilling.GooglePlay.Api;

/// <summary>Gives the OAuth access token for the Google Play Developer API. A seam for tests.</summary>
internal interface IAccessTokenProvider
{
    /// <summary>Returns a valid access token.</summary>
    /// <exception cref="StoreConfigurationException">No service account key is set.</exception>
    /// <exception cref="StoreApiException">The token request failed.</exception>
    Task<string> GetAccessTokenAsync(CancellationToken ct);
}
