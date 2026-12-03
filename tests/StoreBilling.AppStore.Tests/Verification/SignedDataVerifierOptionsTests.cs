using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace StoreBilling.AppStore.Tests.Verification;

public class SignedDataVerifierOptionsTests
{
    [Fact]
    public void Missing_bundle_id_is_a_configuration_error()
    {
        Assert.Throws<StoreConfigurationException>(() => Create(new AppStoreOptions()));
    }

    [Fact]
    public void Root_certificate_that_cannot_be_read_is_a_configuration_error()
    {
        var options = new AppStoreOptions { BundleId = "com.example.app" };
        options.RootCertificates.Add([1, 2, 3]);

        Assert.Throws<StoreConfigurationException>(() => Create(options));
    }

    [Fact]
    public void Null_arguments_are_rejected()
    {
        var options = Options.Create(new AppStoreOptions { BundleId = "com.example.app" });

        Assert.Throws<ArgumentNullException>(() => new SignedDataVerifier(null!, TimeProvider.System, NullLogger<SignedDataVerifier>.Instance));
        Assert.Throws<ArgumentNullException>(() => new SignedDataVerifier(options, null!, NullLogger<SignedDataVerifier>.Instance));
        Assert.Throws<ArgumentNullException>(() => new SignedDataVerifier(options, TimeProvider.System, null!));
    }

    [Fact]
    public void Defaults_match_the_documented_values()
    {
        var options = new AppStoreOptions();

        Assert.Equal(StoreEnvironments.Production | StoreEnvironments.Sandbox, options.AcceptedEnvironments);
        Assert.False(options.EnableOnlineChecks);
        Assert.Equal(TimeSpan.FromSeconds(10), options.OnlineCheckTimeout);
        Assert.Empty(options.RootCertificates);
        Assert.Equal(new Uri("https://api.storekit.apple.com/"), options.ProductionBaseUrl);
        Assert.Equal(new Uri("https://api.storekit-sandbox.apple.com/"), options.SandboxBaseUrl);
        Assert.Null(options.AppAppleId);
    }

    private static SignedDataVerifier Create(AppStoreOptions options) =>
        new(Options.Create(options), TimeProvider.System, NullLogger<SignedDataVerifier>.Instance);
}
