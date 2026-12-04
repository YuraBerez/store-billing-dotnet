using System.Text;
using System.Text.Json;
using Google.Apis.Auth;
using Google.Apis.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.GooglePlay.Http;
using StoreBilling.GooglePlay.Logging;
using StoreBilling.GooglePlay.Serialization;
using StoreBilling.GooglePlay.Verification;

namespace StoreBilling.GooglePlay;

/// <summary>
/// Verifies the OIDC token that Pub/Sub sends with a push request: the RS256 signature with the
/// Google signing keys, the issuer, the audience (<see cref="GooglePlayOptions.PushAudience"/>),
/// the token time (60 seconds of clock skew), and the <c>email</c> and <c>email_verified</c> claims
/// (<see cref="GooglePlayOptions.PushServiceAccountEmail"/>).
/// </summary>
/// <remarks>
/// <c>Google.Apis.Auth</c> keeps the Google signing keys in memory for one hour. It checks the token
/// time with the system clock, not with <see cref="TimeProvider"/>. The token and its claims are never
/// logged and never put in an exception message.
/// </remarks>
public sealed class PushTokenVerifier
{
    /// <summary>The largest accepted <c>Authorization</c> header, in characters.</summary>
    internal const int MaxHeaderLength = 8 * 1024;

    // 9999-12-31T23:59:59Z, the last second that DateTime can hold.
    private const long MaxUnixSeconds = 253402300799;

    private const string BearerPrefix = "Bearer ";

    private static readonly TimeSpan clockTolerance = TimeSpan.FromSeconds(60);

    private static readonly string[] trustedIssuers = ["https://accounts.google.com", "accounts.google.com"];

    private readonly GooglePlayOptions options;
    private readonly Google.Apis.Http.IHttpClientFactory httpClientFactory;
    private readonly ILogger logger;

    /// <summary>Creates the verifier.</summary>
    /// <param name="options">The Google Play options. The push audience and the push service account email are required.</param>
    /// <param name="handlerFactory">
    /// The source of the HTTP handler for the Google signing keys (the named client
    /// <c>StoreBilling.GooglePlay.Auth</c>). Requests have a 30-second timeout and are not retried.
    /// </param>
    /// <param name="logger">The logger.</param>
    public PushTokenVerifier(IOptions<GooglePlayOptions> options, IHttpMessageHandlerFactory handlerFactory, ILogger<PushTokenVerifier> logger)
        : this(options, new GoogleHttpClientFactoryAdapter(handlerFactory), logger)
    {
    }

    internal PushTokenVerifier(IOptions<GooglePlayOptions> options, Google.Apis.Http.IHttpClientFactory httpClientFactory, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(logger);
        this.options = options.Value;
        this.httpClientFactory = httpClientFactory;
        this.logger = logger;
    }

    /// <summary>Verifies the value of the <c>Authorization</c> header of a push request (<c>Bearer &lt;JWT&gt;</c>).</summary>
    /// <param name="authorizationHeader">The header value, or <see langword="null"/> when the request has none.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <exception cref="StoreConfigurationException">The push audience or the push service account email is not set.</exception>
    /// <exception cref="SignatureVerificationException">
    /// The token is missing or not valid: <see cref="VerificationFailure.MalformedData"/>,
    /// <see cref="VerificationFailure.UnsupportedAlgorithm"/> (not RS256),
    /// <see cref="VerificationFailure.InvalidSignature"/> (signature, issuer, audience or time), or
    /// <see cref="VerificationFailure.AppIdentityMismatch"/> (email or email_verified).
    /// </exception>
    /// <exception cref="StoreApiException">The Google signing keys cannot be read (transient). The request is rejected.</exception>
    public async Task VerifyAsync(string? authorizationHeader, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(options.PushAudience) || string.IsNullOrEmpty(options.PushServiceAccountEmail))
        {
            throw new StoreConfigurationException("PushAudience and PushServiceAccountEmail must be set to verify Pub/Sub push requests.");
        }

        var token = ReadBearerToken(authorizationHeader);
        var claims = ReadUnverifiedParts(token);

        try
        {
            await JsonWebSignature.VerifySignedTokenAsync(token, CreateVerificationOptions(), ct).ConfigureAwait(false);
        }
        catch (InvalidJwtException e)
        {
            throw Reject(VerificationFailure.InvalidSignature, "The push token is not valid: signature, issuer, audience or time.", e);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            // The token was read before (ReadUnverifiedParts), so any other error comes from the
            // signing keys: no answer, an error status, or a document that is not a valid JWKS.
            // Fail closed; the sender retries later.
            var reason = e switch
            {
                HttpRequestException { InnerException: TimeoutException } => "timeout",
                HttpRequestException => "request failed",
                OperationCanceledException => "timeout",
                _ when StoreBilling.GooglePlay.Api.HostTimeout.Is(e) => "timeout",
                _ => "invalid key document",
            };
            throw KeysUnavailable(reason, e);
        }

        // Google.Apis.Auth reads an "aud" array as an empty list and then accepts any audience, so
        // the audience is checked here as well.
        if (!claims.HasOnlyAudience(options.PushAudience))
        {
            throw Reject(VerificationFailure.InvalidSignature, "The push token is not valid: signature, issuer, audience or time.");
        }

        if (!string.Equals(claims.Email, options.PushServiceAccountEmail, StringComparison.OrdinalIgnoreCase) || !claims.IsEmailVerified)
        {
            throw Reject(VerificationFailure.AppIdentityMismatch, "The push token is not from the configured service account.");
        }
    }

    private SignatureVerificationException Reject(VerificationFailure failure, string message, Exception? inner = null)
    {
        GooglePlayLog.PushTokenRejected(logger, failure);
        return new SignatureVerificationException(failure, message, inner);
    }

    private StoreApiException KeysUnavailable(string reason, Exception inner)
    {
        GooglePlayLog.SigningKeysUnavailable(logger, reason);
        return new StoreApiException(Store.GooglePlay, "The Google signing keys could not be read.", isTransient: true, inner: inner);
    }

    private string ReadBearerToken(string? header)
    {
        if (string.IsNullOrEmpty(header))
        {
            throw Reject(VerificationFailure.MalformedData, "The push request has no Authorization header.");
        }

        if (header.Length > MaxHeaderLength)
        {
            throw Reject(VerificationFailure.MalformedData, "The Authorization header is larger than 8 KiB.");
        }

        if (!header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw Reject(VerificationFailure.MalformedData, "The Authorization header does not use the Bearer scheme.");
        }

        var token = header[BearerPrefix.Length..].Trim();
        if (token.Length == 0)
        {
            throw Reject(VerificationFailure.MalformedData, "The Authorization header has no token.");
        }

        return token;
    }

    /// <summary>
    /// Decodes the header and the claims before the signature check. It rejects an algorithm other
    /// than RS256, and data that <c>Google.Apis.Auth</c> cannot read, so that every later error comes
    /// from the token check or from the signing keys.
    /// </summary>
    private PushTokenClaims ReadUnverifiedParts(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3 || parts[0].Length == 0 || parts[1].Length == 0 || parts[2].Length == 0)
        {
            throw Reject(VerificationFailure.MalformedData, "The push token is not a JWT with three parts.");
        }

        var headerJson = DecodeBase64Url(parts[0]);
        var payloadJson = DecodeBase64Url(parts[1]);
        _ = DecodeBase64Url(parts[2]);

        JwtHeader? header;
        PushTokenClaims? claims;
        try
        {
            header = JsonSerializer.Deserialize(headerJson, GooglePlayJsonContext.Default.JwtHeader);
            claims = JsonSerializer.Deserialize(payloadJson, GooglePlayJsonContext.Default.PushTokenClaims);
        }
        catch (JsonException e)
        {
            throw Reject(VerificationFailure.MalformedData, "The push token is not valid JSON.", e);
        }

        if (header is null || claims is null)
        {
            throw Reject(VerificationFailure.MalformedData, "The push token is not valid JSON.");
        }

        JsonWebSignature.Header libraryHeader;
        JsonWebSignature.Payload libraryPayload;
        try
        {
            // The same parse that Google.Apis.Auth runs, so that a claim of the wrong type is malformed data here.
            libraryHeader = NewtonsoftJsonSerializer.Instance.Deserialize<JsonWebSignature.Header>(Encoding.UTF8.GetString(headerJson));
            libraryPayload = NewtonsoftJsonSerializer.Instance.Deserialize<JsonWebSignature.Payload>(Encoding.UTF8.GetString(payloadJson));
        }
        catch (Exception e) when (e is Newtonsoft.Json.JsonException or FormatException or InvalidCastException or ArgumentException)
        {
            throw Reject(VerificationFailure.MalformedData, "The push token has a claim of the wrong type.", e);
        }

        // The algorithm is read with the parser of the library (case-insensitive names, last value wins),
        // so the RS256 rule applies to the value that the library uses. The System.Text.Json value must agree.
        if (!string.Equals(libraryHeader.Algorithm, "RS256", StringComparison.Ordinal)
            || !string.Equals(header.Alg, "RS256", StringComparison.Ordinal))
        {
            throw Reject(VerificationFailure.UnsupportedAlgorithm, "The push token must use RS256.");
        }

        // The library converts these values to dates without a range check. A value outside the
        // range throws before the signature is read, and that must not look like a key outage.
        if (!IsUnixTimeInRange(libraryPayload.IssuedAtTimeSeconds)
            || !IsUnixTimeInRange(libraryPayload.ExpirationTimeSeconds)
            || !IsUnixTimeInRange(libraryPayload.NotBeforeTimeSeconds))
        {
            throw Reject(VerificationFailure.MalformedData, "The push token has a time claim that is out of range.");
        }

        return claims;
    }

    private static bool IsUnixTimeInRange(long? seconds) =>
        seconds is null or (>= 0 and <= MaxUnixSeconds);

    private byte[] DecodeBase64Url(string value)
    {
        if (value.Length % 4 == 1)
        {
            throw Reject(VerificationFailure.MalformedData, "A push token part is not valid base64url.");
        }

        var buffer = new char[value.Length + ((4 - (value.Length % 4)) % 4)];
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            buffer[i] = c switch
            {
                >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' => c,
                '-' => '+',
                '_' => '/',
                _ => throw Reject(VerificationFailure.MalformedData, "A push token part is not valid base64url."),
            };
        }

        buffer.AsSpan(value.Length).Fill('=');
        return Convert.FromBase64CharArray(buffer, 0, buffer.Length);
    }

    private SignedTokenVerificationOptions CreateVerificationOptions()
    {
        var verification = new SignedTokenVerificationOptions
        {
            IssuedAtClockTolerance = clockTolerance,
            ExpiryClockTolerance = clockTolerance,
            CertificatesUrl = options.PushCertificatesUrl?.AbsoluteUri,
            HttpClientFactory = httpClientFactory,
        };
        foreach (var issuer in trustedIssuers)
        {
            verification.TrustedIssuers.Add(issuer);
        }

        verification.TrustedAudiences.Add(options.PushAudience);
        return verification;
    }
}
