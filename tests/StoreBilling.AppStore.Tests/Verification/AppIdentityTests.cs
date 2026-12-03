using System.Text.Json.Nodes;
using StoreBilling.AppStore.Tests.TestPki;

namespace StoreBilling.AppStore.Tests.Verification;

public sealed class AppIdentityTests : IDisposable
{
    private readonly TestCertificateAuthority ca = TestCertificateAuthority.Create();

    public void Dispose() => ca.Dispose();

    [Fact]
    public async Task Production_transaction_without_app_apple_id_is_accepted()
    {
        // Signed transactions carry no appAppleId; bundle ID and environment bind them to the app.
        var verifier = VerifierFactory.Create(ca);
        var jws = Sign(TestPayloads.Transaction("Production"));

        var transaction = await verifier.VerifyTransactionAsync(jws);

        Assert.Equal("Production", transaction.Environment);
    }

    [Fact]
    public async Task Transaction_for_another_bundle_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = Sign(TestPayloads.Transaction(bundleId: "com.example.other"));

        await AssertFailure(VerificationFailure.AppIdentityMismatch, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Transaction_without_bundle_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = Sign(TestPayloads.Transaction(bundleId: null));

        await AssertFailure(VerificationFailure.AppIdentityMismatch, () => verifier.VerifyTransactionAsync(jws));
    }

    [Theory]
    [InlineData("Xcode")]
    [InlineData("LocalTesting")]
    public async Task StoreKit_testing_data_is_rejected_before_chain_work(string environment)
    {
        // The chain is not trusted, so a chain check would fail with InvalidCertificateChain.
        using var other = TestCertificateAuthority.Create("Other Test Root");
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(TestPayloads.Transaction(environment).ToJsonString(), other);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.Equal(VerificationFailure.EnvironmentNotAccepted, error.Failure);
        Assert.Contains("StoreKit testing", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("sandbox")]
    [InlineData("")]
    public async Task Unknown_environment_is_rejected(string environment)
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = Sign(TestPayloads.Transaction(environment));

        await AssertFailure(VerificationFailure.EnvironmentNotAccepted, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Missing_environment_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = Sign(TestPayloads.Transaction(environment: null));

        await AssertFailure(VerificationFailure.EnvironmentNotAccepted, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Sandbox_is_rejected_when_not_accepted()
    {
        var verifier = VerifierFactory.Create(ca, o => o.AcceptedEnvironments = StoreEnvironments.Production);

        await AssertFailure(
            VerificationFailure.EnvironmentNotAccepted,
            () => verifier.VerifyTransactionAsync(Sign(TestPayloads.Transaction("Sandbox"))));
        await AssertFailure(
            VerificationFailure.EnvironmentNotAccepted,
            () => verifier.VerifyRenewalInfoAsync(Sign(TestPayloads.RenewalInfo("Sandbox"))));
        await AssertFailure(
            VerificationFailure.EnvironmentNotAccepted,
            () => verifier.VerifyNotificationAsync(Sign(TestPayloads.Notification(environment: "Sandbox"))));
    }

    [Fact]
    public async Task Production_is_rejected_when_only_sandbox_is_accepted()
    {
        var verifier = VerifierFactory.Create(ca, o => o.AcceptedEnvironments = StoreEnvironments.Sandbox);
        var jws = Sign(TestPayloads.Transaction("Production"));

        await AssertFailure(VerificationFailure.EnvironmentNotAccepted, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Renewal_info_has_no_bundle_check()
    {
        var verifier = VerifierFactory.Create(ca, o => o.BundleId = "com.example.other");
        var jws = Sign(TestPayloads.RenewalInfo("Production"));

        var renewal = await verifier.VerifyRenewalInfoAsync(jws);

        Assert.Equal("Production", renewal.Environment);
    }

    [Fact]
    public async Task Renewal_info_with_StoreKit_testing_environment_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = Sign(TestPayloads.RenewalInfo("Xcode"));

        await AssertFailure(VerificationFailure.EnvironmentNotAccepted, () => verifier.VerifyRenewalInfoAsync(jws));
    }

    [Theory]
    [InlineData("data")]
    [InlineData("summary")]
    [InlineData("appData")]
    [InlineData("externalPurchaseToken")]
    [InlineData("unclaimInfo")]
    public async Task Notification_block_with_matching_ids_is_accepted(string block)
    {
        var verifier = VerifierFactory.Create(ca);

        var sandbox = await verifier.VerifyNotificationAsync(Sign(TestPayloads.Notification(block, "Sandbox")));
        var production = await verifier.VerifyNotificationAsync(Sign(TestPayloads.Notification(block, "Production")));

        Assert.Equal("DID_RENEW", sandbox.NotificationType);
        Assert.Equal("DID_RENEW", production.NotificationType);
        Assert.Equal(block == "data", production.Data is not null);
        Assert.Equal(block == "summary", production.Summary is not null);
        Assert.Equal(block == "appData", production.AppData is not null);
        Assert.Equal(block == "externalPurchaseToken", production.ExternalPurchaseToken is not null);
        Assert.Equal(block == "unclaimInfo", production.UnclaimInfo is not null);
    }

    [Theory]
    [InlineData("data")]
    [InlineData("summary")]
    [InlineData("appData")]
    [InlineData("externalPurchaseToken")]
    [InlineData("unclaimInfo")]
    public async Task Notification_block_for_another_bundle_is_rejected(string block)
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = Sign(TestPayloads.Notification(block, bundleId: "com.example.other"));

        await AssertFailure(VerificationFailure.AppIdentityMismatch, () => verifier.VerifyNotificationAsync(jws));
    }

    [Theory]
    [InlineData("data")]
    [InlineData("summary")]
    [InlineData("appData")]
    [InlineData("externalPurchaseToken")]
    [InlineData("unclaimInfo")]
    public async Task Notification_block_without_bundle_is_rejected(string block)
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = Sign(TestPayloads.Notification(block, bundleId: null));

        await AssertFailure(VerificationFailure.AppIdentityMismatch, () => verifier.VerifyNotificationAsync(jws));
    }

    [Theory]
    [InlineData("data")]
    [InlineData("summary")]
    [InlineData("appData")]
    [InlineData("externalPurchaseToken")]
    [InlineData("unclaimInfo")]
    public async Task Production_notification_without_app_apple_id_is_rejected(string block)
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = Sign(TestPayloads.Notification(block, "Production", appAppleId: null));

        await AssertFailure(VerificationFailure.AppIdentityMismatch, () => verifier.VerifyNotificationAsync(jws));
    }

    [Theory]
    [InlineData("data")]
    [InlineData("summary")]
    [InlineData("appData")]
    [InlineData("externalPurchaseToken")]
    [InlineData("unclaimInfo")]
    public async Task Production_notification_with_another_app_apple_id_is_rejected(string block)
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = Sign(TestPayloads.Notification(block, "Production", appAppleId: 999));

        await AssertFailure(VerificationFailure.AppIdentityMismatch, () => verifier.VerifyNotificationAsync(jws));
    }

    [Fact]
    public async Task Sandbox_notification_without_app_apple_id_is_accepted()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = Sign(TestPayloads.Notification(environment: "Sandbox", appAppleId: null));

        var notification = await verifier.VerifyNotificationAsync(jws);

        Assert.Null(notification.Data?.AppAppleId);
    }

    [Fact]
    public async Task Production_notification_is_rejected_when_no_app_apple_id_is_configured()
    {
        var verifier = VerifierFactory.Create(ca, o => o.AppAppleId = null);
        var jws = Sign(TestPayloads.Notification(environment: "Production"));

        await AssertFailure(VerificationFailure.AppIdentityMismatch, () => verifier.VerifyNotificationAsync(jws));
    }

    [Fact]
    public async Task Notification_without_any_block_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var payload = TestPayloads.Notification();
        payload.Remove("data");

        await AssertFailure(VerificationFailure.AppIdentityMismatch, () => verifier.VerifyNotificationAsync(Sign(payload)));
    }

    [Fact]
    public async Task Notification_with_two_blocks_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var payload = TestPayloads.Notification();
        payload["summary"] = TestPayloads.Notification("summary")["summary"]!.DeepClone();

        await AssertFailure(VerificationFailure.MalformedData, () => verifier.VerifyNotificationAsync(Sign(payload)));
    }

    [Fact]
    public async Task Notification_block_with_StoreKit_testing_environment_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = Sign(TestPayloads.Notification("summary", "Xcode"));

        await AssertFailure(VerificationFailure.EnvironmentNotAccepted, () => verifier.VerifyNotificationAsync(jws));
    }

    [Fact]
    public async Task External_purchase_token_environment_comes_from_the_id_prefix()
    {
        var verifier = VerifierFactory.Create(ca, o => o.AcceptedEnvironments = StoreEnvironments.Production);

        await AssertFailure(
            VerificationFailure.EnvironmentNotAccepted,
            () => verifier.VerifyNotificationAsync(Sign(TestPayloads.Notification("externalPurchaseToken", "Sandbox"))));
        var production = await verifier.VerifyNotificationAsync(
            Sign(TestPayloads.Notification("externalPurchaseToken", "Production")));
        Assert.NotNull(production.ExternalPurchaseToken);
    }

    [Fact]
    public async Task Notification_block_that_is_not_an_object_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var payload = TestPayloads.Notification();
        payload.Remove("data");
        payload["summary"] = "text";

        await AssertFailure(VerificationFailure.MalformedData, () => verifier.VerifyNotificationAsync(Sign(payload)));
    }

    private string Sign(JsonObject payload) => TestJws.Sign(payload.ToJsonString(), ca);

    private static async Task AssertFailure(VerificationFailure expected, Func<Task> action)
    {
        var error = await Assert.ThrowsAsync<SignatureVerificationException>(action);
        Assert.Equal(expected, error.Failure);
    }
}
