using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace StoreBilling.AppStore.Tests.TestPki;

/// <summary>The key type of a generated leaf certificate.</summary>
internal enum LeafKeyKind
{
    P256,
    P384,
    Rsa,
}

/// <summary>Options for a generated leaf certificate.</summary>
internal sealed record LeafOptions
{
    public bool WithAppleOid { get; init; } = true;

    public DateTimeOffset NotBefore { get; init; } = TestCertificateAuthority.NotBefore.AddDays(1);

    public DateTimeOffset NotAfter { get; init; } = TestCertificateAuthority.NotAfter.AddDays(-1);

    public LeafKeyKind KeyKind { get; init; } = LeafKeyKind.P256;

    public string? CaIssuersUrl { get; init; }
}

/// <summary>
/// An in-memory certificate authority with the same shape as the Apple chain: root, intermediate
/// with OID 1.2.840.113635.100.6.2.1, leaf with OID 1.2.840.113635.100.6.11.1. Nothing is written
/// to disk.
/// </summary>
internal sealed class TestCertificateAuthority : IDisposable
{
    public const string IntermediateOid = "1.2.840.113635.100.6.2.1";
    public const string LeafOid = "1.2.840.113635.100.6.11.1";

    public static readonly DateTimeOffset NotBefore = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset NotAfter = new(2040, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly List<IDisposable> owned = [];

    private TestCertificateAuthority(string name)
    {
        var key = Own(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        var request = new CertificateRequest($"CN={name}, O=Example", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        Root = Own(request.CreateSelfSigned(NotBefore, NotAfter));
    }

    public X509Certificate2 Root { get; }

    public X509Certificate2 Intermediate { get; private set; } = null!;

    public X509Certificate2 Leaf { get; private set; } = null!;

    /// <summary>The key that signs the JWS. For an RSA leaf this is an unrelated EC key.</summary>
    public ECDsa SigningKey { get; private set; } = null!;

    public IReadOnlyList<byte[]> X5c => [Leaf.RawData, Intermediate.RawData, Root.RawData];

    public static TestCertificateAuthority Create(
        string rootName = "Example Test Root",
        bool intermediateOid = true,
        LeafOptions? leaf = null)
    {
        var ca = new TestCertificateAuthority(rootName);
        ca.Intermediate = ca.IssueIntermediate("Example Test Intermediate", intermediateOid);
        (ca.Leaf, ca.SigningKey) = ca.IssueLeaf(ca.Intermediate, leaf ?? new LeafOptions());
        return ca;
    }

    public X509Certificate2 IssueIntermediate(string name, bool withAppleOid = true)
    {
        var key = Own(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        var request = new CertificateRequest($"CN={name}, O=Example", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Root, true, false));
        if (withAppleOid)
        {
            request.CertificateExtensions.Add(new X509Extension(IntermediateOid, [0x05, 0x00], false));
        }

        using var issued = request.Create(Root, NotBefore.AddDays(1), NotAfter.AddDays(-1), NewSerial());
        return Own(issued.CopyWithPrivateKey(key));
    }

    public (X509Certificate2 Leaf, ECDsa SigningKey) IssueLeaf(X509Certificate2 issuer, LeafOptions options)
    {
        var name = "CN=Example Test Signer, O=Example";
        CertificateRequest request;
        ECDsa signingKey;
        switch (options.KeyKind)
        {
            case LeafKeyKind.Rsa:
                var rsa = Own(RSA.Create(2048));
                request = new CertificateRequest(name, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                signingKey = Own(ECDsa.Create(ECCurve.NamedCurves.nistP256));
                break;
            case LeafKeyKind.P384:
                signingKey = Own(ECDsa.Create(ECCurve.NamedCurves.nistP384));
                request = new CertificateRequest(name, signingKey, HashAlgorithmName.SHA256);
                break;
            default:
                signingKey = Own(ECDsa.Create(ECCurve.NamedCurves.nistP256));
                request = new CertificateRequest(name, signingKey, HashAlgorithmName.SHA256);
                break;
        }

        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(issuer, true, false));
        if (options.WithAppleOid)
        {
            request.CertificateExtensions.Add(new X509Extension(LeafOid, [0x05, 0x00], false));
        }

        if (options.CaIssuersUrl is not null)
        {
            request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(
                null, [options.CaIssuersUrl], false));
        }

        // The explicit generator lets an EC issuer sign an RSA leaf.
        using var issuerKey = issuer.GetECDsaPrivateKey()
            ?? throw new InvalidOperationException("The issuer has no EC private key.");
        var generator = X509SignatureGenerator.CreateForECDsa(issuerKey);
        var leaf = Own(request.Create(issuer.SubjectName, generator, options.NotBefore, options.NotAfter, NewSerial()));
        return (leaf, signingKey);
    }

    public void Dispose()
    {
        foreach (var item in owned)
        {
            item.Dispose();
        }
    }

    private static byte[] NewSerial()
    {
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        return serial;
    }

    private T Own<T>(T item)
        where T : IDisposable
    {
        owned.Add(item);
        return item;
    }
}
