using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.AppStore.Logging;
using StoreBilling.AppStore.Serialization;
using StoreBilling.AppStore.Verification;

namespace StoreBilling.AppStore;

/// <summary>
/// Verifies signed data (JWS) from the App Store: signed transactions, signed renewal info and
/// signed notification payloads.
/// </summary>
/// <remarks>
/// <para>
/// Data is accepted only when all of these are true: the algorithm is ES256; <c>x5c</c> has three
/// certificates and chains to a configured root (default: Apple Root CA - G3) through
/// <c>x5c[1]</c>; the leaf and intermediate have the Apple extensions; the P-256 signature is
/// valid; the bundle ID and, for a Production notification, the app Apple ID match the options;
/// the environment is in <see cref="AppStoreOptions.AcceptedEnvironments"/>.
/// </para>
/// <para>
/// Data with the environment <c>Xcode</c> or <c>LocalTesting</c> (StoreKit testing) is not signed
/// by Apple and is always rejected. With <see cref="AppStoreOptions.EnableOnlineChecks"/> on, the
/// revocation check blocks the calling thread for at most
/// <see cref="AppStoreOptions.OnlineCheckTimeout"/> per URL.
/// </para>
/// <para>This class is thread safe. Register it as a singleton.</para>
/// </remarks>
public sealed class SignedDataVerifier
{
    private const string Production = "Production";
    private const string Sandbox = "Sandbox";

    private readonly AppStoreOptions options;
    private readonly ILogger<SignedDataVerifier> logger;
    private readonly AppleChainValidator chainValidator;

    /// <summary>Creates the verifier.</summary>
    /// <param name="options">The App Store options. <see cref="AppStoreOptions.BundleId"/> is required.</param>
    /// <param name="timeProvider">The clock for online checks.</param>
    /// <param name="logger">The logger.</param>
    /// <exception cref="StoreConfigurationException">The bundle ID is missing or a root certificate cannot be read.</exception>
    public SignedDataVerifier(IOptions<AppStoreOptions> options, TimeProvider timeProvider, ILogger<SignedDataVerifier> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        this.options = options.Value;
        this.logger = logger;
        if (string.IsNullOrWhiteSpace(this.options.BundleId))
        {
            throw new StoreConfigurationException("AppStoreOptions.BundleId is required.");
        }

        chainValidator = new AppleChainValidator(
            LoadRoots(this.options.RootCertificates),
            this.options.EnableOnlineChecks,
            this.options.OnlineCheckTimeout,
            timeProvider);
    }

    /// <summary>Verifies a signed transaction (<c>JWSTransaction</c>) and returns its payload.</summary>
    /// <param name="signedTransaction">The compact JWS.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The verified transaction.</returns>
    /// <exception cref="SignatureVerificationException">The data failed a check.</exception>
    /// <exception cref="StoreApiException">An online revocation check did not complete (transient).</exception>
    public Task<JwsTransaction> VerifyTransactionAsync(string signedTransaction, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(signedTransaction);
        return Run(
            signedTransaction,
            "transaction",
            AppStoreJsonContext.Default.JwsTransaction,
            t => new Identity(t.SignedDate, t.Environment, IdentityCheck.BundleId, t.BundleId, null),
            cancellationToken);
    }

    /// <summary>
    /// Verifies signed renewal info (<c>JWSRenewalInfo</c>) and returns its payload. The payload has
    /// no bundle ID; pair it with a verified transaction with the same <c>originalTransactionId</c>
    /// and environment.
    /// </summary>
    /// <param name="signedRenewalInfo">The compact JWS.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The verified renewal info.</returns>
    /// <exception cref="SignatureVerificationException">The data failed a check.</exception>
    /// <exception cref="StoreApiException">An online revocation check did not complete (transient).</exception>
    public Task<JwsRenewalInfo> VerifyRenewalInfoAsync(string signedRenewalInfo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(signedRenewalInfo);
        return Run(
            signedRenewalInfo,
            "renewal info",
            AppStoreJsonContext.Default.JwsRenewalInfo,
            r => new Identity(r.SignedDate, r.Environment, IdentityCheck.None, null, null),
            cancellationToken);
    }

    /// <summary>
    /// Verifies a signed notification payload (<c>signedPayload</c> of App Store Server
    /// Notifications V2) and returns it. The nested signed transaction and renewal info are not
    /// verified here.
    /// </summary>
    /// <param name="signedPayload">The compact JWS.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The verified notification payload.</returns>
    /// <exception cref="SignatureVerificationException">The data failed a check.</exception>
    /// <exception cref="StoreApiException">An online revocation check did not complete (transient).</exception>
    public Task<NotificationPayload> VerifyNotificationAsync(string signedPayload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(signedPayload);
        return Run(
            signedPayload,
            "notification",
            AppStoreJsonContext.Default.NotificationPayload,
            NotificationIdentity.From,
            cancellationToken);
    }

    private static X509Certificate2Collection LoadRoots(IList<byte[]> configured)
    {
        var source = configured.Count > 0 ? configured.ToList() : AppleRootCertificates.Default;
        var roots = new X509Certificate2Collection();
        foreach (var der in source)
        {
            try
            {
                roots.Add(AppleRootCertificates.Load(der));
            }
            catch (CryptographicException e)
            {
                throw new StoreConfigurationException("AppStoreOptions.RootCertificates contains data that is not a DER certificate.", e);
            }
        }

        return roots;
    }

    private static void CheckEnvironmentValue(string? environment)
    {
        switch (environment)
        {
            case null or Production or Sandbox:
                return;
            case "Xcode" or "LocalTesting":
                throw new SignatureVerificationException(
                    VerificationFailure.EnvironmentNotAccepted,
                    "StoreKit testing data (Xcode or LocalTesting environment) is not signed by Apple and is not accepted.");
            default:
                throw new SignatureVerificationException(
                    VerificationFailure.EnvironmentNotAccepted,
                    "The environment of the signed data is not known.");
        }
    }

    private static void CheckSignature(X509Certificate2 leaf, JwsParts parts)
    {
        using var key = leaf.GetECDsaPublicKey()
            ?? throw new SignatureVerificationException(
                VerificationFailure.InvalidSignature, "The signing certificate does not have an EC public key.");
        if (!IsP256(key))
        {
            throw new SignatureVerificationException(
                VerificationFailure.InvalidSignature, "The signing key is not a P-256 key.");
        }

        if (parts.Signature.Length != 64
            || !key.VerifyData(parts.SigningInput, parts.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        {
            throw new SignatureVerificationException(
                VerificationFailure.InvalidSignature, "The signature does not match the signed data.");
        }
    }

    private static bool IsP256(ECDsa key)
    {
        if (key.KeySize != 256)
        {
            return false;
        }

        var curve = key.ExportParameters(false).Curve;
        return curve.IsNamed
            && (curve.Oid.Value == "1.2.840.10045.3.1.7"
                || curve.Oid.FriendlyName is "nistP256" or "ECDSA_P256" or "secp256r1" or "prime256v1");
    }

    private Task<T> Run<T>(
        string jws,
        string dataKind,
        JsonTypeInfo<T> typeInfo,
        Func<T, Identity> identityOf,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }

        try
        {
            return Task.FromResult(Verify(jws, typeInfo, identityOf));
        }
        catch (SignatureVerificationException e)
        {
            AppStoreLog.SignedDataRejected(logger, e.Failure, dataKind);
            return Task.FromException<T>(e);
        }
        catch (StoreApiException e)
        {
            AppStoreLog.RevocationCheckIncomplete(logger, dataKind);
            return Task.FromException<T>(e);
        }
    }

    private T Verify<T>(string jws, JsonTypeInfo<T> typeInfo, Func<T, Identity> identityOf)
    {
        // 1. Format.
        var parts = JwsReader.Read(jws);
        T payload;
        try
        {
            payload = JsonSerializer.Deserialize(parts.Payload, typeInfo)
                ?? throw new SignatureVerificationException(VerificationFailure.MalformedData, "The payload is empty.");
        }
        catch (JsonException e)
        {
            throw new SignatureVerificationException(VerificationFailure.MalformedData, "The payload is not valid JSON for its type.", e);
        }

        // 2. Algorithm and x5c shape.
        if (!string.Equals(parts.Header.Alg, "ES256", StringComparison.Ordinal))
        {
            throw new SignatureVerificationException(VerificationFailure.UnsupportedAlgorithm, "Only the ES256 algorithm is accepted.");
        }

        var x5c = DecodeX5c(parts.Header.X5c);

        // 3. Environment value, before any chain work.
        var identity = identityOf(payload);
        CheckEnvironmentValue(identity.Environment);

        // 4 and 5. Chain at signedDate (offline) or now with revocation (online).
        var signedDate = ReadSignedDate(identity.SignedDate);
        using (var leaf = chainValidator.Validate(x5c, signedDate, out var fromCache))
        {
            if (fromCache)
            {
                AppStoreLog.ChainCacheHit(logger);
            }

            // 6. Signature.
            CheckSignature(leaf, parts);
        }

        // 7. App identity.
        CheckAppIdentity(identity);

        // 8. Accepted environment.
        var environment = identity.Environment switch
        {
            Production => StoreEnvironment.Production,
            Sandbox => StoreEnvironment.Sandbox,
            _ => (StoreEnvironment?)null,
        };
        if (environment is null || !options.AcceptedEnvironments.Includes(environment.Value))
        {
            throw new SignatureVerificationException(
                VerificationFailure.EnvironmentNotAccepted, "The environment of the signed data is not accepted.");
        }

        return payload;
    }

    private static List<byte[]> DecodeX5c(IReadOnlyList<string>? x5c)
    {
        if (x5c is not { Count: 3 })
        {
            throw new SignatureVerificationException(
                VerificationFailure.InvalidCertificateChain, "The x5c header must have exactly three certificates.");
        }

        var result = new List<byte[]>(3);
        foreach (var entry in x5c)
        {
            try
            {
                result.Add(Convert.FromBase64String(entry ?? ""));
            }
            catch (FormatException e)
            {
                throw new SignatureVerificationException(
                    VerificationFailure.InvalidCertificateChain, "An x5c entry is not valid base64.", e);
            }
        }

        return result;
    }

    private static DateTimeOffset ReadSignedDate(long? signedDate)
    {
        if (signedDate is null)
        {
            throw new SignatureVerificationException(VerificationFailure.MalformedData, "The payload has no signedDate.");
        }

        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(signedDate.Value);
        }
        catch (ArgumentOutOfRangeException e)
        {
            throw new SignatureVerificationException(VerificationFailure.MalformedData, "The signedDate is out of range.", e);
        }
    }

    private void CheckAppIdentity(Identity identity)
    {
        if (identity.Check == IdentityCheck.None)
        {
            return;
        }

        if (identity.Check == IdentityCheck.NoBlock)
        {
            throw new SignatureVerificationException(
                VerificationFailure.AppIdentityMismatch, "The notification has no block that identifies the app.");
        }

        if (!string.Equals(identity.BundleId, options.BundleId, StringComparison.Ordinal))
        {
            throw new SignatureVerificationException(
                VerificationFailure.AppIdentityMismatch, "The bundle ID does not match the configured app.");
        }

        if (identity.Check == IdentityCheck.BundleIdAndProductionAppAppleId
            && identity.Environment == Production
            && (identity.AppAppleId is null || identity.AppAppleId != options.AppAppleId))
        {
            throw new SignatureVerificationException(
                VerificationFailure.AppIdentityMismatch, "The app Apple ID does not match the configured app.");
        }
    }
}
