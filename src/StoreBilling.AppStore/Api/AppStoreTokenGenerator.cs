using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using StoreBilling.AppStore.Verification;

namespace StoreBilling.AppStore.Api;

/// <summary>
/// Creates the ES256 JSON Web Token for the App Store Server API. Apple asks for a new token for
/// each request, so no token is cached. The private key is imported once and kept here, never in
/// the typed HTTP client. Thread safe; register it as a singleton.
/// </summary>
internal sealed class AppStoreTokenGenerator : IDisposable
{
    internal const string Audience = "appstoreconnect-v1";
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly ECDsa? key;
    private readonly string issuerId;
    private readonly string keyId;
    private readonly string bundleId;
    private readonly TimeProvider timeProvider;

    public AppStoreTokenGenerator(IOptions<AppStoreOptions> options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var value = options.Value;
        this.timeProvider = timeProvider;
        issuerId = value.IssuerId;
        keyId = value.KeyId;
        bundleId = value.BundleId;
        key = Credentials.Count(value) switch
        {
            0 => null,
            3 => ImportKey(value.PrivateKeyPem),
            _ => throw new StoreConfigurationException(Credentials.PartialMessage),
        };
    }

    /// <summary><see langword="true"/> when the API credentials are set.</summary>
    public bool HasCredentials => key is not null;

    /// <summary>Imports a PKCS#8 PEM key and checks that it is a P-256 key.</summary>
    /// <exception cref="StoreConfigurationException">The key cannot be read or is not P-256.</exception>
    public static ECDsa ImportKey(string pem)
    {
        var ecdsa = ECDsa.Create();
        try
        {
            ecdsa.ImportFromPem(pem);
            if (!EcCurves.IsP256(ecdsa))
            {
                throw new StoreConfigurationException("AppStoreOptions.PrivateKeyPem is not a P-256 key.");
            }

            return ecdsa;
        }
        catch (Exception e) when (e is ArgumentException or CryptographicException)
        {
            ecdsa.Dispose();
            throw new StoreConfigurationException("AppStoreOptions.PrivateKeyPem is not a valid PKCS#8 PEM EC key.", e);
        }
        catch
        {
            ecdsa.Dispose();
            throw;
        }
    }

    /// <summary>Creates a new signed token.</summary>
    /// <exception cref="StoreConfigurationException">The API credentials are not set.</exception>
    public string CreateToken()
    {
        if (key is null)
        {
            throw new StoreConfigurationException(
                "The App Store Server API credentials (IssuerId, KeyId, PrivateKeyPem) are not set.");
        }

        var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        var header = Write(writer =>
        {
            writer.WriteString("alg", "ES256");
            writer.WriteString("kid", keyId);
            writer.WriteString("typ", "JWT");
        });
        var claims = Write(writer =>
        {
            writer.WriteString("iss", issuerId);
            writer.WriteNumber("iat", now);
            writer.WriteNumber("exp", now + (long)Lifetime.TotalSeconds);
            writer.WriteString("aud", Audience);
            writer.WriteString("bid", bundleId);
        });

        var signingInput = Base64Url(header) + "." + Base64Url(claims);
        var signature = key.SignData(
            Encoding.ASCII.GetBytes(signingInput),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return signingInput + "." + Base64Url(signature);
    }

    public void Dispose() => key?.Dispose();

    private static byte[] Write(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>The rule for the three API credentials: all set or none set.</summary>
internal static class Credentials
{
    public const string PartialMessage =
        "Set all three App Store Server API credentials (IssuerId, KeyId, PrivateKeyPem) or none.";

    public static int Count(AppStoreOptions options) =>
        (string.IsNullOrWhiteSpace(options.IssuerId) ? 0 : 1)
        + (string.IsNullOrWhiteSpace(options.KeyId) ? 0 : 1)
        + (string.IsNullOrWhiteSpace(options.PrivateKeyPem) ? 0 : 1);
}
