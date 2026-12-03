using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace StoreBilling.AppStore.Verification;

/// <summary>
/// Validates the <c>x5c</c> chain of an App Store JWS: leaf, Apple intermediate, configured root.
/// </summary>
/// <remarks>
/// Only the configured roots are trusted; <c>x5c[2]</c> is ignored. The built chain must be
/// exactly leaf, <c>x5c[1]</c>, configured root. <see cref="X509ChainPolicy.DisableCertificateDownloads"/>
/// is always on: no issuer certificate is fetched from an AIA URL. On Linux and Windows this does
/// not stop revocation downloads. On macOS one switch controls all network use, so with online
/// checks on the platform can fetch AIA too; the pin on <c>x5c[1]</c> rejects any other issuer.
/// </remarks>
internal sealed class AppleChainValidator
{
    /// <summary>Extension of the Apple Worldwide Developer Relations intermediate.</summary>
    public const string IntermediateOid = "1.2.840.113635.100.6.2.1";

    /// <summary>Extension of the App Store receipt signing leaf (from Apple's App Store Server Libraries).</summary>
    public const string LeafOid = "1.2.840.113635.100.6.11.1";

    private const X509ChainStatusFlags RevocationUnknownFlags =
        X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation;

    private readonly X509Certificate2Collection roots;
    private readonly bool onlineChecks;
    private readonly TimeSpan onlineTimeout;
    private readonly TimeProvider timeProvider;
    private readonly VerifiedChainCache cache;

    public AppleChainValidator(
        X509Certificate2Collection roots,
        bool onlineChecks,
        TimeSpan onlineTimeout,
        TimeProvider timeProvider)
    {
        this.roots = roots;
        this.onlineChecks = onlineChecks;
        this.onlineTimeout = onlineTimeout;
        this.timeProvider = timeProvider;
        cache = new VerifiedChainCache(timeProvider);
    }

    /// <summary>
    /// Validates the chain and returns the leaf certificate. The caller disposes it.
    /// <paramref name="signedDate"/> is the validation time when online checks are off.
    /// <paramref name="fromCache"/> is <see langword="true"/> when an earlier online check is reused.
    /// </summary>
    /// <exception cref="SignatureVerificationException">The chain is not valid.</exception>
    /// <exception cref="StoreApiException">An online revocation check did not complete (transient).</exception>
    public X509Certificate2 Validate(IReadOnlyList<byte[]> x5c, DateTimeOffset signedDate, out bool fromCache)
    {
        fromCache = false;
        var certificates = new List<X509Certificate2>(3);
        try
        {
            foreach (var der in x5c)
            {
                certificates.Add(LoadCertificate(der));
            }

            var leaf = certificates[0];
            var intermediate = certificates[1];
            if (onlineChecks && cache.Contains(leaf.RawData, intermediate.RawData))
            {
                fromCache = true;
            }
            else
            {
                BuildAndCheck(leaf, intermediate, signedDate);
                if (onlineChecks)
                {
                    cache.Add(leaf.RawData, intermediate.RawData);
                }
            }

            certificates.RemoveAt(0);
            return leaf;
        }
        finally
        {
            foreach (var certificate in certificates)
            {
                certificate.Dispose();
            }
        }
    }

    private static X509Certificate2 LoadCertificate(byte[] der)
    {
        try
        {
            return AppleRootCertificates.Load(der);
        }
        catch (CryptographicException e)
        {
            throw Invalid("An x5c entry is not a certificate.", e);
        }
    }

    private static bool SameCertificate(X509Certificate2 a, X509Certificate2 b) =>
        a.RawData.AsSpan().SequenceEqual(b.RawData);

    private static SignatureVerificationException Invalid(string message, Exception? inner = null) =>
        new(VerificationFailure.InvalidCertificateChain, message, inner);

    private void BuildAndCheck(X509Certificate2 leaf, X509Certificate2 intermediate, DateTimeOffset signedDate)
    {
        using var chain = new X509Chain();
        var policy = chain.ChainPolicy;
        policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        policy.CustomTrustStore.AddRange(roots);
        policy.ExtraStore.Add(intermediate);
        policy.DisableCertificateDownloads = true;
        policy.VerificationTimeIgnored = false;
        if (onlineChecks)
        {
            policy.VerificationTime = timeProvider.GetUtcNow().UtcDateTime;
            policy.RevocationMode = X509RevocationMode.Online;
            policy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
            policy.UrlRetrievalTimeout = onlineTimeout;
        }
        else
        {
            policy.VerificationTime = signedDate.UtcDateTime;
            policy.RevocationMode = X509RevocationMode.NoCheck;
        }

        var built = chain.Build(leaf);
        try
        {
            if (!built)
            {
                ThrowForStatus(chain.ChainStatus);
            }

            var elements = chain.ChainElements;
            if (elements.Count != 3
                || !SameCertificate(elements[0].Certificate, leaf)
                || !SameCertificate(elements[1].Certificate, intermediate)
                || !roots.Cast<X509Certificate2>().Any(root => SameCertificate(elements[2].Certificate, root)))
            {
                throw Invalid("The certificate chain is not leaf, x5c intermediate, trusted root.");
            }

            if (elements[0].Certificate.Extensions[LeafOid] is null)
            {
                throw Invalid("The signing certificate is not an App Store signing certificate.");
            }

            if (elements[1].Certificate.Extensions[IntermediateOid] is null)
            {
                throw Invalid("The intermediate certificate is not an Apple intermediate.");
            }
        }
        finally
        {
            foreach (var element in chain.ChainElements)
            {
                element.Certificate.Dispose();
            }
        }
    }

    private void ThrowForStatus(X509ChainStatus[] statuses)
    {
        var flags = X509ChainStatusFlags.NoError;
        foreach (var status in statuses)
        {
            flags |= status.Status;
        }

        if (flags.HasFlag(X509ChainStatusFlags.Revoked))
        {
            throw Invalid("A certificate in the chain is revoked.");
        }

        if ((flags & ~RevocationUnknownFlags) != X509ChainStatusFlags.NoError || !onlineChecks)
        {
            throw Invalid("The certificate chain is not valid or not trusted.");
        }

        throw new StoreApiException(
            Store.AppStore,
            "The certificate revocation check did not complete. Try again later.",
            isTransient: true);
    }
}
