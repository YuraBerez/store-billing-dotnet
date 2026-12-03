using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using StoreBilling.AppStore.Tests.TestPki;

namespace StoreBilling.AppStore.Tests.Verification;

public sealed class ChainValidationTests : IDisposable
{
    private readonly TestCertificateAuthority ca = TestCertificateAuthority.Create();

    public void Dispose() => ca.Dispose();

    [Fact]
    public async Task Two_entry_x5c_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(Transaction(), ca.X5c.Take(2), ca.SigningKey);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Four_entry_x5c_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(Transaction(), [.. ca.X5c, ca.Root.RawData], ca.SigningKey);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Missing_x5c_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.SignRaw("{\"alg\":\"ES256\"}", Transaction(), ca.SigningKey);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task X5c_entry_that_is_not_a_certificate_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(Transaction(), [ca.Leaf.RawData, [1, 2, 3], ca.Root.RawData], ca.SigningKey);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Theory]
    [InlineData(X509ContentType.Pfx)]
    [InlineData(X509ContentType.Pkcs7)]
    public async Task X5c_entry_that_is_a_container_is_rejected(X509ContentType type)
    {
        var verifier = VerifierFactory.Create(ca);
        var container = new X509Certificate2Collection(ca.Intermediate).Export(type, "pw")
            ?? throw new InvalidOperationException("The export returned no data.");
        var jws = TestJws.Sign(Transaction(), [ca.Leaf.RawData, container, ca.Root.RawData], ca.SigningKey);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task X5c_entry_that_is_not_base64_is_rejected()
    {
        var verifier = VerifierFactory.Create(ca);
        var header = $"{{\"alg\":\"ES256\",\"x5c\":[\"{Convert.ToBase64String(ca.Leaf.RawData)}\",\"***\",\"{Convert.ToBase64String(ca.Root.RawData)}\"]}}";
        var jws = TestJws.SignRaw(header, Transaction(), ca.SigningKey);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Chain_to_another_root_is_rejected()
    {
        using var other = TestCertificateAuthority.Create("Other Test Root");
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(Transaction(), other);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Embedded_apple_root_does_not_trust_the_test_chain()
    {
        var verifier = VerifierFactory.Create(ca, o => o.RootCertificates.Clear());
        var jws = TestJws.Sign(Transaction(), ca);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Root_in_x5c_is_not_trusted()
    {
        using var other = TestCertificateAuthority.Create("Other Test Root");
        var verifier = VerifierFactory.Create(other);
        var jws = TestJws.Sign(Transaction(), ca);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Third_x5c_entry_is_ignored_when_the_configured_root_matches()
    {
        using var other = TestCertificateAuthority.Create("Other Test Root");
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(Transaction(), [ca.Leaf.RawData, ca.Intermediate.RawData, other.Root.RawData], ca.SigningKey);

        var transaction = await verifier.VerifyTransactionAsync(jws);

        Assert.Equal(TestPayloads.TransactionId, transaction.TransactionId);
    }

    [Fact]
    public async Task Any_of_several_configured_roots_is_trusted()
    {
        using var other = TestCertificateAuthority.Create("Other Test Root");
        var verifier = VerifierFactory.Create(other, o => o.RootCertificates.Add(ca.Root.RawData));
        var jws = TestJws.Sign(Transaction(), ca);

        var transaction = await verifier.VerifyTransactionAsync(jws);

        Assert.Equal(TestPayloads.TransactionId, transaction.TransactionId);
    }

    [Fact]
    public async Task Leaf_without_apple_oid_is_rejected()
    {
        using var noOid = TestCertificateAuthority.Create(leaf: new LeafOptions { WithAppleOid = false });
        var verifier = VerifierFactory.Create(noOid);
        var jws = TestJws.Sign(Transaction(), noOid);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Intermediate_without_apple_oid_is_rejected()
    {
        using var noOid = TestCertificateAuthority.Create(intermediateOid: false);
        var verifier = VerifierFactory.Create(noOid);
        var jws = TestJws.Sign(Transaction(), noOid);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Leaf_expired_at_signed_date_is_rejected()
    {
        using var expired = TestCertificateAuthority.Create(leaf: new LeafOptions
        {
            NotBefore = new DateTimeOffset(2021, 1, 1, 0, 0, 0, TimeSpan.Zero),
            NotAfter = new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero),
        });
        var verifier = VerifierFactory.Create(expired);
        var jws = TestJws.Sign(Transaction(), expired);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Leaf_not_yet_valid_at_signed_date_is_rejected()
    {
        using var future = TestCertificateAuthority.Create(leaf: new LeafOptions
        {
            NotBefore = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero),
            NotAfter = new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero),
        });
        var verifier = VerifierFactory.Create(future);
        var jws = TestJws.Sign(Transaction(), future);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Offline_mode_validates_the_chain_at_signed_date()
    {
        // The leaf expired before the clock time, but it was valid at signedDate.
        using var old = TestCertificateAuthority.Create(leaf: new LeafOptions
        {
            NotBefore = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            NotAfter = new DateTimeOffset(2025, 12, 31, 0, 0, 0, TimeSpan.Zero),
        });
        var time = new FakeTimeProvider(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var verifier = VerifierFactory.Create(old, timeProvider: time);
        var jws = TestJws.Sign(Transaction(), old);

        var transaction = await verifier.VerifyTransactionAsync(jws);

        Assert.Equal(TestPayloads.TransactionId, transaction.TransactionId);
    }

    [Fact]
    public async Task Online_mode_validates_the_chain_at_the_current_time()
    {
        using var old = TestCertificateAuthority.Create(leaf: new LeafOptions
        {
            NotBefore = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            NotAfter = new DateTimeOffset(2025, 12, 31, 0, 0, 0, TimeSpan.Zero),
        });
        var time = new FakeTimeProvider(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var verifier = VerifierFactory.Create(old, o => o.EnableOnlineChecks = true, time);
        var jws = TestJws.Sign(Transaction(), old);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Online_mode_without_revocation_data_fails_closed_as_transient()
    {
        var time = new FakeTimeProvider(TestPayloads.SignedDate);
        var verifier = VerifierFactory.Create(
            ca,
            o =>
            {
                o.EnableOnlineChecks = true;
                o.OnlineCheckTimeout = TimeSpan.FromSeconds(2);
            },
            time);
        var jws = TestJws.Sign(Transaction(), ca);

        var error = await Assert.ThrowsAsync<StoreApiException>(() => verifier.VerifyTransactionAsync(jws));

        Assert.True(error.IsTransient);
        Assert.Equal(Store.AppStore, error.Store);
    }

    [Fact]
    public async Task Other_intermediate_under_the_same_root_is_rejected()
    {
        // The leaf is issued by the real intermediate; x5c[1] is another valid intermediate.
        using var other = ca.IssueIntermediate("Example Other Intermediate");
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(Transaction(), [ca.Leaf.RawData, other.RawData, ca.Root.RawData], ca.SigningKey);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Leaf_issued_by_the_root_is_rejected_even_with_a_valid_intermediate_in_x5c()
    {
        // The chain builder finds leaf -> root (2 elements); x5c[1] is not part of the chain.
        var (leaf, key) = ca.IssueLeaf(ca.Root, new LeafOptions());
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(Transaction(), [leaf.RawData, ca.Intermediate.RawData, ca.Root.RawData], key);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));
    }

    [Fact]
    public async Task Offline_mode_downloads_no_missing_issuer()
    {
        // The leaf points (AIA caIssuers) to a local listener for its issuer. x5c[1] is another
        // intermediate, so the issuer is missing. The verifier must fail without a download.
        using var listener = new ConnectionCounter();
        using var hidden = ca.IssueIntermediate("Example Hidden Intermediate");
        var (leaf, key) = ca.IssueLeaf(hidden, new LeafOptions { CaIssuersUrl = listener.Url + "issuer.cer" });
        using var other = ca.IssueIntermediate("Example Other Intermediate");
        var verifier = VerifierFactory.Create(ca);
        var jws = TestJws.Sign(Transaction(), [leaf.RawData, other.RawData, ca.Root.RawData], key);

        await AssertFailure(VerificationFailure.InvalidCertificateChain, () => verifier.VerifyTransactionAsync(jws));

        Assert.Equal(0, listener.Connections);
    }

    private static string Transaction(Action<JsonObject>? change = null)
    {
        var payload = TestPayloads.Transaction();
        change?.Invoke(payload);
        return payload.ToJsonString();
    }

    private static async Task AssertFailure(VerificationFailure expected, Func<Task> action)
    {
        var error = await Assert.ThrowsAsync<SignatureVerificationException>(action);
        Assert.Equal(expected, error.Failure);
    }

    /// <summary>A loopback TCP listener that counts incoming connections and closes them.</summary>
    private sealed class ConnectionCounter : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private int connections;

        public ConnectionCounter()
        {
            listener.Start();
            _ = AcceptLoopAsync();
        }

        public string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";

        public int Connections => Volatile.Read(ref connections);

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
            stop.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(stop.Token);
                    Interlocked.Increment(ref connections);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // The listener stopped.
            }
        }
    }
}
