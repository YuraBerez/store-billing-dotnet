using System.Security.Cryptography;
using StoreBilling.AppStore.Verification;

namespace StoreBilling.AppStore.Tests.Verification;

public class AppleRootCertificatesTests
{
    // SHA-256 of https://www.apple.com/certificateauthority/AppleRootCA-G3.cer
    private const string AppleRootCaG3Sha256 = "63343ABFB89A6A03EBB57E9B3F5FA7BE7C4F5C756F3017B3A8C488C3653E9179";

    [Fact]
    public void Embedded_resource_matches_the_pinned_fingerprint()
    {
        using var stream = typeof(SignedDataVerifier).Assembly.GetManifestResourceStream("StoreBilling.AppStore.AppleRootCA-G3.cer");
        Assert.NotNull(stream);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);

        Assert.Equal(AppleRootCaG3Sha256, Convert.ToHexString(SHA256.HashData(buffer.ToArray())));
    }

    [Fact]
    public void Default_roots_contain_only_apple_root_ca_g3()
    {
        var roots = AppleRootCertificates.Default;

        var root = Assert.Single(roots);
        Assert.Equal(AppleRootCaG3Sha256, Convert.ToHexString(SHA256.HashData(root)));
    }

    [Fact]
    public void Loaded_certificate_is_the_apple_root()
    {
        using var certificate = AppleRootCertificates.Load(AppleRootCertificates.Default[0]);

        Assert.Contains("CN=Apple Root CA - G3", certificate.Subject, StringComparison.Ordinal);
    }
}
