using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using StoreBilling.AppStore.Tests.Fakes;
using StoreBilling.AppStore.Tests.TestPki;

namespace StoreBilling.AppStore.Tests.Facade;

public sealed class AppStoreVerifierTests : IDisposable
{
    private const string ProductionHost = "api.storekit.apple.com";
    private const string SandboxHost = "api.storekit-sandbox.apple.com";
    private const string RenewalTransactionId = "1000000000000009";

    private readonly TestCertificateAuthority ca = TestCertificateAuthority.Create();
    private readonly TestApiKey key = new();
    private readonly Dictionary<string, Func<HttpResponseMessage>> routes = [];

    public void Dispose()
    {
        ca.Dispose();
        key.Dispose();
    }

    [Fact]
    public async Task Jws_subscription_proof_calls_only_its_own_environment()
    {
        AddTransactionInfo(SandboxHost, TestPayloads.TransactionId, Transaction("Sandbox"));
        AddStatuses(SandboxHost, TestPayloads.OriginalTransactionId, Transaction("Sandbox"), Renewal("Sandbox"), status: 1);
        var (verifier, handler) = Create();

        var snapshot = await verifier.VerifySubscriptionAsync(Proof(Sign(Transaction("Sandbox"))));

        Assert.Equal(SubscriptionStatus.Active, snapshot.Status);
        Assert.Equal(StoreEnvironment.Sandbox, snapshot.Environment);
        Assert.Equal(TestPayloads.OriginalTransactionId, snapshot.SubscriptionId);
        Assert.Equal([TestPayloads.ProductId], snapshot.ProductIds);
        Assert.True(snapshot.AutoRenews);
        Assert.All(handler.Requests, r => Assert.Equal(SandboxHost, r.Uri.Host));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Subscription_is_observed_before_the_statuses_call()
    {
        AddTransactionInfo(ProductionHost, TestPayloads.TransactionId, Transaction("Production"));
        AddStatuses(ProductionHost, TestPayloads.OriginalTransactionId, Transaction("Production"), Renewal("Production"), status: 1);
        var clock = AdvanceOnEveryCall();
        var (verifier, handler) = Create(clock: clock);

        var snapshot = await verifier.VerifySubscriptionAsync(Proof(TestPayloads.TransactionId));

        // Transaction info moves the clock to +1 s; the statuses call (the state) starts there.
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(ApiHarness.Now.AddSeconds(1), snapshot.ObservedAt);
    }

    [Fact]
    public async Task Production_signed_transaction_without_app_apple_id_is_accepted()
    {
        AddTransactionInfo(ProductionHost, TestPayloads.TransactionId, Transaction("Production"));
        AddStatuses(ProductionHost, TestPayloads.OriginalTransactionId, Transaction("Production"), Renewal("Production"), status: 2);
        var (verifier, _) = Create();

        var snapshot = await verifier.VerifySubscriptionAsync(Proof(Sign(Transaction("Production"))));

        Assert.Equal(StoreEnvironment.Production, snapshot.Environment);
        Assert.Equal(SubscriptionStatus.Expired, snapshot.Status);
    }

    [Fact]
    public async Task Transaction_id_falls_back_to_sandbox_on_not_found()
    {
        routes[Key(ProductionHost, TransactionPath(TestPayloads.TransactionId))] = () => FakeHttpMessageHandler.Error(HttpStatusCode.NotFound, 4040010);
        AddTransactionInfo(SandboxHost, TestPayloads.TransactionId, Transaction("Sandbox"));
        AddStatuses(SandboxHost, TestPayloads.OriginalTransactionId, Transaction("Sandbox"), Renewal("Sandbox"), status: 1);
        var (verifier, handler) = Create();

        var snapshot = await verifier.VerifySubscriptionAsync(Proof(TestPayloads.TransactionId));

        Assert.Equal(StoreEnvironment.Sandbox, snapshot.Environment);
        Assert.Equal([ProductionHost, SandboxHost, SandboxHost], handler.Requests.Select(r => r.Uri.Host));
    }

    [Theory]
    [InlineData(4040002L)]
    [InlineData(4040004L)]
    public async Task Retryable_not_found_does_not_fall_back(long errorCode)
    {
        routes[Key(ProductionHost, TransactionPath(TestPayloads.TransactionId))] = () => FakeHttpMessageHandler.Error(HttpStatusCode.NotFound, errorCode);
        var (verifier, handler) = Create();

        var e = await Assert.ThrowsAsync<StoreApiException>(() => verifier.VerifySubscriptionAsync(Proof(TestPayloads.TransactionId)));

        Assert.True(e.IsTransient);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task No_fallback_when_sandbox_is_not_accepted()
    {
        routes[Key(ProductionHost, TransactionPath(TestPayloads.TransactionId))] = () => FakeHttpMessageHandler.Error(HttpStatusCode.NotFound, 4040010);
        var (verifier, handler) = Create(o => o.AcceptedEnvironments = StoreEnvironments.Production);

        var e = await Assert.ThrowsAsync<StoreApiException>(() => verifier.VerifySubscriptionAsync(Proof(TestPayloads.TransactionId)));

        Assert.Equal("4040010", e.ErrorCode);
        Assert.False(e.IsTransient);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Only_sandbox_accepted_calls_sandbox_only()
    {
        AddTransactionInfo(SandboxHost, TestPayloads.TransactionId, Transaction("Sandbox"));
        AddStatuses(SandboxHost, TestPayloads.OriginalTransactionId, Transaction("Sandbox"), Renewal("Sandbox"), status: 1);
        var (verifier, handler) = Create(o => o.AcceptedEnvironments = StoreEnvironments.Sandbox);

        await verifier.VerifySubscriptionAsync(Proof(TestPayloads.TransactionId));

        Assert.All(handler.Requests, r => Assert.Equal(SandboxHost, r.Uri.Host));
    }

    [Fact]
    public async Task Renewal_transaction_id_finds_the_subscription_through_transaction_info()
    {
        var renewalTransaction = Transaction("Production");
        renewalTransaction["transactionId"] = RenewalTransactionId;
        AddTransactionInfo(ProductionHost, RenewalTransactionId, renewalTransaction);
        AddStatuses(ProductionHost, TestPayloads.OriginalTransactionId, Transaction("Production"), Renewal("Production"), status: 1);
        var (verifier, handler) = Create();

        var snapshot = await verifier.VerifySubscriptionAsync(Proof(RenewalTransactionId));

        Assert.Equal(TestPayloads.OriginalTransactionId, snapshot.SubscriptionId);
        Assert.EndsWith("/inApps/v1/subscriptions/" + TestPayloads.OriginalTransactionId, handler.Requests[1].Uri.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Subscription_not_in_statuses_is_not_found()
    {
        AddTransactionInfo(ProductionHost, TestPayloads.TransactionId, Transaction("Production"));
        var other = Transaction("Production");
        other["originalTransactionId"] = "1000000000000077";
        AddStatuses(ProductionHost, TestPayloads.OriginalTransactionId, other, Renewal("Production"), status: 1, originalTransactionId: "1000000000000077");
        var (verifier, _) = Create();

        var e = await Assert.ThrowsAsync<StoreApiException>(() => verifier.VerifySubscriptionAsync(Proof(TestPayloads.TransactionId)));

        Assert.Equal(404, e.StatusCode);
        Assert.False(e.IsTransient);
    }

    [Theory]
    [InlineData("1000000000000077", "Production")]
    [InlineData(TestPayloads.OriginalTransactionId, "Sandbox")]
    public async Task Renewal_info_of_another_subscription_or_environment_is_rejected(string originalTransactionId, string environment)
    {
        AddTransactionInfo(ProductionHost, TestPayloads.TransactionId, Transaction("Production"));
        var renewal = Renewal(environment);
        renewal["originalTransactionId"] = originalTransactionId;
        AddStatuses(ProductionHost, TestPayloads.OriginalTransactionId, Transaction("Production"), renewal, status: 1);
        var (verifier, _) = Create();

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifySubscriptionAsync(Proof(TestPayloads.TransactionId)));

        Assert.Equal(VerificationFailure.AppIdentityMismatch, e.Failure);
    }

    [Fact]
    public async Task Transaction_from_another_environment_than_called_is_rejected()
    {
        AddTransactionInfo(ProductionHost, TestPayloads.TransactionId, Transaction("Sandbox"));
        var (verifier, _) = Create();

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifySubscriptionAsync(Proof(TestPayloads.TransactionId)));

        Assert.Equal(VerificationFailure.AppIdentityMismatch, e.Failure);
    }

    [Theory]
    [InlineData("Non-Consumable", true)]
    [InlineData("Auto-Renewable Subscription", false)]
    [InlineData("Consumable", false)]
    [InlineData("Non-Renewing Subscription", false)]
    [InlineData("Something New", false)]
    public async Task Purchase_accepts_only_non_consumables(string type, bool accepted)
    {
        var transaction = OneTime(type);
        AddTransactionInfo(ProductionHost, TestPayloads.TransactionId, transaction);
        var (verifier, _) = Create();

        var task = verifier.VerifyPurchaseAsync(Proof(TestPayloads.TransactionId, "lifetime_unlock"));

        if (accepted)
        {
            var snapshot = await task;
            Assert.Equal(PurchaseState.Purchased, snapshot.State);
            Assert.Equal("lifetime_unlock", Assert.Single(snapshot.LineItems).ProductId);
        }
        else
        {
            var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => task);
            Assert.Equal(VerificationFailure.ProductMismatch, e.Failure);
        }
    }

    [Fact]
    public async Task Purchase_with_another_product_id_is_a_mismatch()
    {
        AddTransactionInfo(ProductionHost, TestPayloads.TransactionId, OneTime("Non-Consumable"));
        var (verifier, _) = Create();

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(
            () => verifier.VerifyPurchaseAsync(Proof(TestPayloads.TransactionId, "other_product")));

        Assert.Equal(VerificationFailure.ProductMismatch, e.Failure);
    }

    [Fact]
    public async Task Jws_purchase_proof_reads_the_current_state_from_the_api()
    {
        var refunded = OneTime("Non-Consumable");
        refunded["revocationDate"] = TestPayloads.SignedDate.ToUnixTimeMilliseconds();
        refunded["revocationReason"] = 0;
        AddTransactionInfo(ProductionHost, TestPayloads.TransactionId, refunded);
        var clock = AdvanceOnEveryCall();
        var (verifier, handler) = Create(clock: clock);

        var snapshot = await verifier.VerifyPurchaseAsync(Proof(Sign(OneTime("Non-Consumable")), "lifetime_unlock"));

        Assert.Equal(PurchaseState.Refunded, snapshot.State);
        Assert.Equal(ApiHarness.Now, snapshot.ObservedAt);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Proof_for_another_store_is_a_configuration_error()
    {
        var (verifier, handler) = Create();
        var proof = new PurchaseProof(Store.GooglePlay, TestPayloads.ProductId, "token");

        await Assert.ThrowsAsync<StoreConfigurationException>(() => verifier.VerifySubscriptionAsync(proof));
        await Assert.ThrowsAsync<StoreConfigurationException>(() => verifier.VerifyPurchaseAsync(proof));
        await Assert.ThrowsAsync<StoreConfigurationException>(() => verifier.AcknowledgeAsync(proof));
        await Assert.ThrowsAsync<ArgumentException>(() => verifier.VerifySubscriptionAsync(Proof(" ")));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Acknowledge_is_a_no_op()
    {
        var (verifier, handler) = Create();

        await verifier.AcknowledgeAsync(Proof(TestPayloads.TransactionId));

        Assert.Equal(Store.AppStore, verifier.Store);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Without_credentials_a_proof_needs_configuration()
    {
        var (verifier, handler) = Create(o =>
        {
            o.IssuerId = "";
            o.KeyId = "";
            o.PrivateKeyPem = "";
        });

        await Assert.ThrowsAsync<StoreConfigurationException>(() => verifier.VerifySubscriptionAsync(Proof(TestPayloads.TransactionId)));
        Assert.Empty(handler.Requests);
    }

    private static PurchaseProof Proof(string token, string productId = TestPayloads.ProductId) =>
        new(Store.AppStore, productId, token);

    private static string Key(string host, string path) => host + path;

    private static string TransactionPath(string transactionId) => "/inApps/v1/transactions/" + transactionId;

    private static JsonObject Transaction(string environment) => TestPayloads.Transaction(environment);

    private static JsonObject Renewal(string environment) => TestPayloads.RenewalInfo(environment);

    private static JsonObject OneTime(string type)
    {
        var transaction = TestPayloads.Transaction("Production");
        transaction["type"] = type;
        transaction["productId"] = "lifetime_unlock";
        transaction["originalTransactionId"] = TestPayloads.TransactionId;
        transaction.Remove("expiresDate");
        return transaction;
    }

    private string Sign(JsonObject payload) => TestJws.Sign(payload.ToJsonString(), ca);

    private void AddTransactionInfo(string host, string transactionId, JsonObject transaction)
    {
        var body = new JsonObject { ["signedTransactionInfo"] = Sign(transaction) }.ToJsonString();
        routes[Key(host, TransactionPath(transactionId))] = () => FakeHttpMessageHandler.Response(HttpStatusCode.OK, body);
    }

    private void AddStatuses(
        string host,
        string requestedId,
        JsonObject transaction,
        JsonObject renewal,
        int status,
        string originalTransactionId = TestPayloads.OriginalTransactionId)
    {
        var body = new JsonObject
        {
            ["environment"] = transaction["environment"]?.GetValue<string>(),
            ["bundleId"] = TestPayloads.BundleId,
            ["data"] = new JsonArray(new JsonObject
            {
                ["subscriptionGroupIdentifier"] = "20000001",
                ["lastTransactions"] = new JsonArray(new JsonObject
                {
                    ["status"] = status,
                    ["originalTransactionId"] = originalTransactionId,
                    ["signedTransactionInfo"] = Sign(transaction),
                    ["signedRenewalInfo"] = Sign(renewal),
                }),
            }),
        }.ToJsonString();
        routes[Key(host, "/inApps/v1/subscriptions/" + requestedId)] = () => FakeHttpMessageHandler.Response(HttpStatusCode.OK, body);
    }

    /// <summary>Moves the returned clock forward by one second in every API call that has a route.</summary>
    private FakeTimeProvider AdvanceOnEveryCall()
    {
        var clock = new FakeTimeProvider(ApiHarness.Now);
        foreach (var (route, respond) in routes.ToList())
        {
            routes[route] = () =>
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                return respond();
            };
        }

        return clock;
    }

    private (AppStoreVerifier Verifier, FakeHttpMessageHandler Handler) Create(Action<AppStoreOptions>? configure = null, TimeProvider? clock = null)
    {
        var handler = FakeHttpMessageHandler.Route(uri =>
            routes.TryGetValue(uri.Host + uri.AbsolutePath, out var respond)
                ? respond()
                : FakeHttpMessageHandler.Error(HttpStatusCode.NotFound, 4040010));
        var options = ApiHarness.Options(key, o =>
        {
            o.RootCertificates.Add(ca.Root.RawData);
            configure?.Invoke(o);
        });
        var signedDataVerifier = new SignedDataVerifier(
            Options.Create(options), TimeProvider.System, NullLogger<SignedDataVerifier>.Instance);
        var client = ApiHarness.Client(handler, options, clock);
        return (new AppStoreVerifier(signedDataVerifier, client, Options.Create(options), NullLogger<AppStoreVerifier>.Instance), handler);
    }
}
