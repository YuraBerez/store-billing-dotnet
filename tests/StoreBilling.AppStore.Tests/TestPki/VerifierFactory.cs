using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace StoreBilling.AppStore.Tests.TestPki;

internal static class VerifierFactory
{
    /// <summary>A verifier that trusts only the root of <paramref name="ca"/>.</summary>
    public static SignedDataVerifier Create(
        TestCertificateAuthority ca,
        Action<AppStoreOptions>? configure = null,
        TimeProvider? timeProvider = null)
    {
        var options = new AppStoreOptions
        {
            BundleId = TestPayloads.BundleId,
            AppAppleId = TestPayloads.AppAppleId,
        };
        options.RootCertificates.Add(ca.Root.RawData);
        configure?.Invoke(options);
        return new SignedDataVerifier(
            Options.Create(options),
            timeProvider ?? TimeProvider.System,
            NullLogger<SignedDataVerifier>.Instance);
    }
}
