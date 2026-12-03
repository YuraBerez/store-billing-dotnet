using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace StoreBilling.AppStore.Verification;

/// <summary>The embedded Apple root certificates and a DER certificate loader.</summary>
internal static class AppleRootCertificates
{
    /// <summary>The manifest resource name of Apple Root CA - G3.</summary>
    public const string ResourceName = "StoreBilling.AppStore.AppleRootCA-G3.cer";

    /// <summary>
    /// SHA-256 of https://www.apple.com/certificateauthority/AppleRootCA-G3.cer. A changed file
    /// fails at load time and in the tests.
    /// </summary>
    public const string AppleRootCaG3Sha256 = "63343ABFB89A6A03EBB57E9B3F5FA7BE7C4F5C756F3017B3A8C488C3653E9179";

    private static readonly Lazy<IReadOnlyList<byte[]>> defaults = new(LoadDefaults);

    /// <summary>The DER bytes of the default roots (Apple Root CA - G3 only).</summary>
    public static IReadOnlyList<byte[]> Default => defaults.Value;

    /// <summary>Loads one DER-encoded certificate. Throws <see cref="CryptographicException"/> when it is not one.</summary>
    public static X509Certificate2 Load(byte[] der)
    {
        // Reject PKCS#12 and PKCS#7 before any load: they trigger key derivation and are not DER certificates.
        if (X509Certificate2.GetCertContentType(der) != X509ContentType.Cert)
        {
            throw new CryptographicException("The data is not a single DER certificate.");
        }

#if NET9_0_OR_GREATER
        return X509CertificateLoader.LoadCertificate(der);
#else
        return new X509Certificate2(der);
#endif
    }

    private static IReadOnlyList<byte[]> LoadDefaults()
    {
        using var stream = typeof(AppleRootCertificates).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The embedded Apple root certificate is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var der = buffer.ToArray();
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(der)), AppleRootCaG3Sha256, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The embedded Apple root certificate does not match its fingerprint.");
        }

        return [der];
    }
}
