using System.Text.Json.Nodes;
using StoreBilling.AppStore.Tests.TestPki;

namespace StoreBilling.AppStore.Tests.Verification;

public sealed class SignedDataVerifierTests : IDisposable
{
    private readonly TestCertificateAuthority ca = TestCertificateAuthority.Create();

    public void Dispose() => ca.Dispose();

    [Fact]
    public async Task Valid_transaction_is_decoded()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(TestPayloads.Transaction().ToJsonString(), ca);

        var transaction = await verifier.VerifyTransactionAsync(jws);

        Assert.Equal(TestPayloads.TransactionId, transaction.TransactionId);
        Assert.Equal(TestPayloads.OriginalTransactionId, transaction.OriginalTransactionId);
        Assert.Equal(TestPayloads.BundleId, transaction.BundleId);
        Assert.Equal(TestPayloads.ProductId, transaction.ProductId);
        Assert.Equal("Sandbox", transaction.Environment);
        Assert.Equal("Auto-Renewable Subscription", transaction.Type);
        Assert.Equal(4990, transaction.Price);
        Assert.Equal("USD", transaction.Currency);
        Assert.Equal(1, transaction.Quantity);
        Assert.Equal(1, transaction.OfferType);
        Assert.Equal("PURCHASED", transaction.InAppOwnershipType);
        Assert.Equal(TestPayloads.SignedDate.ToUnixTimeMilliseconds(), transaction.SignedDate);
        Assert.False(transaction.IsUpgraded);
    }

    [Fact]
    public async Task Valid_renewal_info_is_decoded()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(TestPayloads.RenewalInfo().ToJsonString(), ca);

        var renewal = await verifier.VerifyRenewalInfoAsync(jws);

        Assert.Equal(TestPayloads.OriginalTransactionId, renewal.OriginalTransactionId);
        Assert.Equal(TestPayloads.ProductId, renewal.AutoRenewProductId);
        Assert.Equal(1, renewal.AutoRenewStatus);
        Assert.Equal(4990, renewal.RenewalPrice);
        Assert.Equal(["winback_1"], renewal.EligibleWinBackOfferIds);
        Assert.Equal("Sandbox", renewal.Environment);
    }

    [Theory]
    [InlineData("notificationType")]
    [InlineData("notificationUUID")]
    [InlineData("signedDate")]
    public async Task Notification_missing_a_required_field_is_rejected(string field)
    {
        var verifier = VerifierFactory.Create(ca);
        var payload = TestPayloads.Notification();
        payload.Remove(field);
        var jws = TestJws.Sign(payload.ToJsonString(), ca);

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyNotificationAsync(jws));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Theory]
    [InlineData("notificationType")]
    [InlineData("notificationUUID")]
    public async Task Notification_with_a_null_required_field_is_rejected(string field)
    {
        var verifier = VerifierFactory.Create(ca);
        var payload = TestPayloads.Notification();
        payload[field] = null;
        var jws = TestJws.Sign(payload.ToJsonString(), ca);

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyNotificationAsync(jws));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Fact]
    public async Task Valid_notification_is_decoded()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(TestPayloads.Notification().ToJsonString(), ca);

        var notification = await verifier.VerifyNotificationAsync(jws);

        Assert.Equal("DID_RENEW", notification.NotificationType);
        Assert.Equal("BILLING_RECOVERY", notification.Subtype);
        Assert.Equal("002e14d5-51f5-4503-b5a8-c3a1af68eb20", notification.NotificationUuid);
        Assert.Equal("2.0", notification.Version);
        Assert.NotNull(notification.Data);
        Assert.Equal(TestPayloads.AppAppleId, notification.Data.AppAppleId);
        Assert.Equal(TestPayloads.BundleId, notification.Data.BundleId);
        Assert.Equal("Sandbox", notification.Data.Environment);
        Assert.Equal(1, notification.Data.Status);
        Assert.Equal("synthetic.signed.transaction", notification.Data.SignedTransactionInfo);
        Assert.Null(notification.Summary);
    }

    [Fact]
    public async Task Unknown_fields_and_new_enum_values_do_not_fail()
    {
        var verifier = VerifierFactory.Create(ca);
        var payload = TestPayloads.Transaction();
        payload["type"] = "Some Future Type";
        payload["inAppOwnershipType"] = "FUTURE_VALUE";
        payload["someNewField"] = new JsonObject { ["nested"] = 1 };
        var jws = TestJws.Sign(payload.ToJsonString(), ca);

        var transaction = await verifier.VerifyTransactionAsync(jws);

        Assert.Equal("Some Future Type", transaction.Type);
        Assert.Equal("FUTURE_VALUE", transaction.InAppOwnershipType);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("a.b")]
    [InlineData("a.b.c.d")]
    [InlineData("!!!.###.$$$")]
    public async Task Malformed_compact_jws_is_rejected(string value)
    {
        var verifier = VerifierFactory.Create(ca);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(value));

        Assert.Equal(VerificationFailure.MalformedData, error.Failure);
    }

    [Fact]
    public async Task Input_larger_than_64_KiB_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var payload = TestPayloads.Transaction();
        payload["padding"] = new string('x', 64 * 1024);
        var jws = TestJws.Sign(payload.ToJsonString(), ca);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.Equal(VerificationFailure.MalformedData, error.Failure);
    }

    [Fact]
    public async Task Payload_that_is_not_json_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign("not json", ca);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.Equal(VerificationFailure.MalformedData, error.Failure);
    }

    [Fact]
    public async Task Header_that_is_not_json_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.SignRaw("{", TestPayloads.Transaction().ToJsonString(), ca.SigningKey);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.Equal(VerificationFailure.MalformedData, error.Failure);
    }

    [Fact]
    public async Task Payload_with_wrong_field_type_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var payload = TestPayloads.Transaction();
        payload["price"] = "not a number";
        var jws = TestJws.Sign(payload.ToJsonString(), ca);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.Equal(VerificationFailure.MalformedData, error.Failure);
    }

    [Fact]
    public async Task Missing_signed_date_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var payload = TestPayloads.Transaction();
        payload.Remove("signedDate");
        var jws = TestJws.Sign(payload.ToJsonString(), ca);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.Equal(VerificationFailure.MalformedData, error.Failure);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("HS256")]
    [InlineData("RS256")]
    [InlineData("ES384")]
    public async Task Other_algorithms_are_rejected(string alg)
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(TestPayloads.Transaction().ToJsonString(), ca, alg);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.Equal(VerificationFailure.UnsupportedAlgorithm, error.Failure);
    }

    [Fact]
    public async Task Missing_algorithm_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var header = $"{{\"x5c\":[\"{Convert.ToBase64String(ca.Leaf.RawData)}\"]}}";
        var jws = TestJws.SignRaw(header, TestPayloads.Transaction().ToJsonString(), ca.SigningKey);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.Equal(VerificationFailure.UnsupportedAlgorithm, error.Failure);
    }

    [Fact]
    public async Task Tampered_payload_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(TestPayloads.Transaction().ToJsonString(), ca);
        var payload = TestPayloads.Transaction();
        payload["productId"] = "premium_yearly";

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(
            () => verifier.VerifyTransactionAsync(TestJws.ReplacePayload(jws, payload.ToJsonString())));

        Assert.Equal(VerificationFailure.InvalidSignature, error.Failure);
    }

    [Fact]
    public async Task Forged_signed_date_is_rejected_by_the_signature()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(TestPayloads.Transaction().ToJsonString(), ca);
        var payload = TestPayloads.Transaction();
        payload["signedDate"] = TestPayloads.SignedDate.AddDays(-100).ToUnixTimeMilliseconds();

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(
            () => verifier.VerifyTransactionAsync(TestJws.ReplacePayload(jws, payload.ToJsonString())));

        Assert.Equal(VerificationFailure.InvalidSignature, error.Failure);
    }

    [Fact]
    public async Task Tampered_signature_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var parts = TestJws.Sign(TestPayloads.Transaction().ToJsonString(), ca).Split('.');
        var signature = Convert.FromBase64String(Pad(parts[2]));
        signature[10] ^= 0xFF;
        var jws = parts[0] + "." + parts[1] + "." + TestJws.Base64Url(signature);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.Equal(VerificationFailure.InvalidSignature, error.Failure);
    }

    [Fact]
    public async Task Signature_from_another_key_is_rejected()
    {
        using var other = TestCertificateAuthority.Create();
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(TestPayloads.Transaction().ToJsonString(), ca.X5c, other.SigningKey);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.Equal(VerificationFailure.InvalidSignature, error.Failure);
    }

    [Fact]
    public async Task Der_encoded_signature_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.SignDer(TestPayloads.Transaction().ToJsonString(), ca);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.Equal(VerificationFailure.InvalidSignature, error.Failure);
    }

    [Fact]
    public async Task Rsa_leaf_is_rejected()
    {
        using var rsa = TestCertificateAuthority.Create(leaf: new LeafOptions { KeyKind = LeafKeyKind.Rsa });
        var verifier = VerifierFactory.Create(rsa);
        var jws = TestJws.Sign(TestPayloads.Transaction().ToJsonString(), rsa);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.Equal(VerificationFailure.InvalidSignature, error.Failure);
    }

    [Fact]
    public async Task P384_leaf_is_rejected()
    {
        using var p384 = TestCertificateAuthority.Create(leaf: new LeafOptions { KeyKind = LeafKeyKind.P384 });
        var verifier = VerifierFactory.Create(p384);
        var jws = TestJws.Sign(TestPayloads.Transaction().ToJsonString(), p384);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.Equal(VerificationFailure.InvalidSignature, error.Failure);
    }

    [Fact]
    public async Task Error_messages_do_not_contain_the_payload()
    {
        var verifier = VerifierFactory.Create(ca);
        var payload = TestPayloads.Transaction(bundleId: "com.example.other");
        var jws = TestJws.Sign(payload.ToJsonString(), ca);

        var error = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.DoesNotContain("com.example.other", error.Message);
        Assert.DoesNotContain(TestPayloads.TransactionId, error.Message);
        Assert.DoesNotContain(jws, error.Message);
    }

    [Fact]
    public async Task Canceled_token_throws_operation_canceled()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(TestPayloads.Transaction().ToJsonString(), ca);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => verifier.VerifyTransactionAsync(jws, cts.Token));
    }

    [Fact]
    public async Task Null_input_throws_argument_null()
    {
        var verifier = VerifierFactory.Create(ca);

        await Assert.ThrowsAsync<ArgumentNullException>(() => verifier.VerifyTransactionAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => verifier.VerifyRenewalInfoAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => verifier.VerifyNotificationAsync(null!));
    }

    private static string Pad(string base64Url)
    {
        var s = base64Url.Replace('-', '+').Replace('_', '/');
        return s.PadRight(s.Length + ((4 - (s.Length % 4)) % 4), '=');
    }
}
