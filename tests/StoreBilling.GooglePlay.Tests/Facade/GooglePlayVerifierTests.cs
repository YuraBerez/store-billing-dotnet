using System.Net;
using Microsoft.Extensions.Time.Testing;
using StoreBilling.GooglePlay.Tests.Fakes;

namespace StoreBilling.GooglePlay.Tests.Facade;

public sealed class GooglePlayVerifierTests
{
    private const string SubscriptionPath = "purchases/subscriptionsv2/tokens/";
    private const string ProductPath = "purchases/productsv2/tokens/";

    private static string SubscriptionJson(string state = "SUBSCRIPTION_STATE_ACTIVE", string ack = "ACKNOWLEDGEMENT_STATE_PENDING", bool test = false) => $$"""
        {
          "subscriptionState": "{{state}}",
          "acknowledgementState": "{{ack}}",
          {{(test ? "\"testPurchase\": {}," : "")}}
          "lineItems": [ { "productId": "premium_monthly", "expiryTime": "2026-04-01T00:00:00Z" } ]
        }
        """;

    private static string ProductJson(string state = "PURCHASED", string ack = "ACKNOWLEDGEMENT_STATE_PENDING", bool test = false) => $$"""
        {
          "purchaseStateContext": { "purchaseState": "{{state}}" },
          "acknowledgementState": "{{ack}}",
          {{(test ? "\"testPurchaseContext\": { \"fopType\": \"TEST\" }," : "")}}
          "productLineItem": [ { "productId": "lifetime_unlock", "productOfferDetails": { "quantity": 1, "refundableQuantity": 1 } } ]
        }
        """;

    private static PurchaseProof Proof(string productId = "premium_monthly") => new(Store.GooglePlay, productId, ApiHarness.Token);

    private static GooglePlayVerifier Verifier(FakeHttpMessageHandler handler, GooglePlayOptions? options = null)
    {
        options ??= ApiHarness.Options();
        return new GooglePlayVerifier(
            ApiHarness.Client(handler, options),
            Microsoft.Extensions.Options.Options.Create(options),
            new ListLogger<GooglePlayVerifier>());
    }

    private static FakeHttpMessageHandler Api(Func<string, HttpResponseMessage> route) =>
        FakeHttpMessageHandler.Route(request => route(request.RequestUri!.AbsoluteUri[ApiHarness.ApiRoot.Length..]));

    [Fact]
    public void Store_is_google_play()
    {
        Assert.Equal(Store.GooglePlay, Verifier(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}")).Store);
    }

    [Fact]
    public async Task Proof_for_another_store_is_a_configuration_error()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}");
        var proof = new PurchaseProof(Store.AppStore, "premium_monthly", ApiHarness.Token);
        var verifier = Verifier(handler);

        await Assert.ThrowsAsync<StoreConfigurationException>(() => verifier.VerifySubscriptionAsync(proof));
        await Assert.ThrowsAsync<StoreConfigurationException>(() => verifier.VerifyPurchaseAsync(proof));
        await Assert.ThrowsAsync<StoreConfigurationException>(() => verifier.AcknowledgeAsync(proof));
        await Assert.ThrowsAsync<ArgumentNullException>(() => verifier.VerifySubscriptionAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => verifier.VerifySubscriptionAsync(new PurchaseProof(Store.GooglePlay, "x", " ")));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Subscription_is_verified_without_a_product_check()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, SubscriptionJson());

        var snapshot = await Verifier(handler).VerifySubscriptionAsync(Proof("another_product"));

        Assert.Equal(["premium_monthly"], snapshot.ProductIds);
        Assert.Equal(SubscriptionStatus.Active, snapshot.Status);
        Assert.EndsWith(SubscriptionPath + ApiHarness.Token, Assert.Single(handler.Requests).Uri.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Verified_snapshots_are_observed_after_the_api_response()
    {
        var clock = new FakeTimeProvider(ApiHarness.Now);
        var handler = FakeHttpMessageHandler.Route(request =>
        {
            clock.Advance(TimeSpan.FromSeconds(2));
            return FakeHttpMessageHandler.Response(
                HttpStatusCode.OK,
                request.RequestUri!.AbsoluteUri.Contains(ProductPath, StringComparison.Ordinal) ? ProductJson() : SubscriptionJson());
        });
        var options = ApiHarness.Options();
        var verifier = new GooglePlayVerifier(
            ApiHarness.Client(handler, options, timeProvider: clock),
            Microsoft.Extensions.Options.Options.Create(options),
            new ListLogger<GooglePlayVerifier>());

        var subscription = await verifier.VerifySubscriptionAsync(Proof());
        Assert.Equal(ApiHarness.Now.AddSeconds(2), subscription.ObservedAt);

        var purchase = await verifier.VerifyPurchaseAsync(Proof("lifetime_unlock"));
        Assert.Equal(ApiHarness.Now.AddSeconds(4), purchase.ObservedAt);
    }

    [Fact]
    public async Task Revoked_subscription_verified_directly_is_expired_without_reason()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, SubscriptionJson("SUBSCRIPTION_STATE_EXPIRED"));

        var snapshot = await Verifier(handler).VerifySubscriptionAsync(Proof());

        Assert.Equal(SubscriptionStatus.Expired, snapshot.Status);
        Assert.Equal(RevocationReason.None, snapshot.RevocationReason);
    }

    [Fact]
    public async Task Test_purchase_is_rejected_when_sandbox_is_not_accepted()
    {
        var options = ApiHarness.Options(o => o.AcceptedEnvironments = StoreEnvironments.Production);

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(FakeHttpMessageHandler.Json(HttpStatusCode.OK, SubscriptionJson(test: true)), options).VerifySubscriptionAsync(Proof()));
        var p = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(FakeHttpMessageHandler.Json(HttpStatusCode.OK, ProductJson(test: true)), options).VerifyPurchaseAsync(Proof("lifetime_unlock")));

        Assert.Equal(VerificationFailure.EnvironmentNotAccepted, e.Failure);
        Assert.Equal(VerificationFailure.EnvironmentNotAccepted, p.Failure);
    }

    [Fact]
    public async Task Production_purchase_is_rejected_when_only_sandbox_is_accepted()
    {
        var options = ApiHarness.Options(o => o.AcceptedEnvironments = StoreEnvironments.Sandbox);

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(FakeHttpMessageHandler.Json(HttpStatusCode.OK, SubscriptionJson()), options).VerifySubscriptionAsync(Proof()));

        Assert.Equal(VerificationFailure.EnvironmentNotAccepted, e.Failure);
    }

    [Fact]
    public async Task Test_purchase_is_accepted_by_default()
    {
        var snapshot = await Verifier(FakeHttpMessageHandler.Json(HttpStatusCode.OK, ProductJson(test: true))).VerifyPurchaseAsync(Proof("lifetime_unlock"));

        Assert.Equal(StoreEnvironment.Sandbox, snapshot.Environment);
        Assert.Equal(PurchaseState.Purchased, snapshot.State);
    }

    [Fact]
    public async Task One_time_purchase_needs_the_product_of_the_proof()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, ProductJson());

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(handler).VerifyPurchaseAsync(Proof("premium_monthly")));

        Assert.Equal(VerificationFailure.ProductMismatch, e.Failure);
        Assert.EndsWith(ProductPath + ApiHarness.Token, Assert.Single(handler.Requests).Uri.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Acknowledge_subscription_uses_the_product_id_from_google()
    {
        var handler = Api(path => path.StartsWith(SubscriptionPath, StringComparison.Ordinal)
            ? FakeHttpMessageHandler.Response(HttpStatusCode.OK, SubscriptionJson())
            : FakeHttpMessageHandler.Response(HttpStatusCode.OK, ""));

        await Verifier(handler).AcknowledgeAsync(Proof("client_sent_value"));

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(HttpMethod.Post, handler.Requests[1].Method);
        Assert.EndsWith("purchases/subscriptions/premium_monthly/tokens/test-token-0001:acknowledge", handler.Requests[1].Uri.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Typed_subscription_acknowledge_skips_the_probe()
    {
        var handler = Api(path => path.StartsWith(SubscriptionPath, StringComparison.Ordinal)
            ? FakeHttpMessageHandler.Response(HttpStatusCode.OK, SubscriptionJson())
            : FakeHttpMessageHandler.Response(HttpStatusCode.NoContent, ""));

        await Verifier(handler).AcknowledgeSubscriptionAsync(ApiHarness.Token);

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Acknowledged_subscription_is_not_acknowledged_again()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, SubscriptionJson(ack: "ACKNOWLEDGEMENT_STATE_ACKNOWLEDGED"));

        await Verifier(handler).AcknowledgeAsync(Proof());

        Assert.Equal(HttpMethod.Get, Assert.Single(handler.Requests).Method);
    }

    [Fact]
    public async Task Pending_subscription_cannot_be_acknowledged()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, SubscriptionJson("SUBSCRIPTION_STATE_PENDING"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Verifier(handler).AcknowledgeAsync(Proof()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Verifier(handler).AcknowledgeSubscriptionAsync(ApiHarness.Token));
        Assert.All(handler.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Fact]
    public async Task Subscription_without_items_cannot_be_acknowledged()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, """{"subscriptionState":"SUBSCRIPTION_STATE_ACTIVE","lineItems":[]}""");

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Verifier(handler).AcknowledgeSubscriptionAsync(ApiHarness.Token));

        Assert.False(e.IsTransient);
    }

    [Fact]
    public async Task One_time_purchase_is_acknowledged_through_the_probe()
    {
        var handler = Api(path => path switch
        {
            _ when path.StartsWith(SubscriptionPath, StringComparison.Ordinal) => FakeHttpMessageHandler.Error(HttpStatusCode.BadRequest, "invalid"),
            _ when path.StartsWith(ProductPath, StringComparison.Ordinal) => FakeHttpMessageHandler.Response(HttpStatusCode.OK, ProductJson()),
            _ => FakeHttpMessageHandler.Response(HttpStatusCode.NoContent, ""),
        });

        await Verifier(handler).AcknowledgeAsync(Proof("lifetime_unlock"));

        Assert.Equal(3, handler.Requests.Count);
        Assert.EndsWith("purchases/products/lifetime_unlock/tokens/test-token-0001:acknowledge", handler.Requests[2].Uri.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Typed_purchase_acknowledge_skips_the_probe()
    {
        var handler = Api(path => path.StartsWith(ProductPath, StringComparison.Ordinal)
            ? FakeHttpMessageHandler.Response(HttpStatusCode.OK, ProductJson())
            : FakeHttpMessageHandler.Response(HttpStatusCode.NoContent, ""));

        await Verifier(handler).AcknowledgePurchaseAsync("lifetime_unlock", ApiHarness.Token);

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Acknowledged_purchase_is_not_acknowledged_again()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, ProductJson(ack: "ACKNOWLEDGEMENT_STATE_ACKNOWLEDGED"));

        await Verifier(handler).AcknowledgePurchaseAsync("lifetime_unlock", ApiHarness.Token);

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Pending_purchase_cannot_be_acknowledged()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, ProductJson("PENDING"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Verifier(handler).AcknowledgePurchaseAsync("lifetime_unlock", ApiHarness.Token));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Purchase_acknowledge_checks_the_product()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, ProductJson());

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(handler).AcknowledgePurchaseAsync("other_product", ApiHarness.Token));

        Assert.Equal(VerificationFailure.ProductMismatch, e.Failure);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task When_both_reads_fail_the_second_error_is_thrown()
    {
        var handler = Api(path => path.StartsWith(SubscriptionPath, StringComparison.Ordinal)
            ? FakeHttpMessageHandler.Error(HttpStatusCode.BadRequest, "subscriptionError")
            : FakeHttpMessageHandler.Error(HttpStatusCode.NotFound, "productError"));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Verifier(handler).AcknowledgeAsync(Proof()));

        Assert.Equal("productError", e.ErrorCode);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Transient_error_stops_the_probe(HttpStatusCode status)
    {
        var handler = FakeHttpMessageHandler.Route(_ => FakeHttpMessageHandler.Error(status));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Verifier(handler).AcknowledgeAsync(Proof()));

        Assert.True(e.IsTransient);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Invalid_subscription_body_stops_the_probe()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, "not json");

        await Assert.ThrowsAsync<StoreApiException>(() => Verifier(handler).AcknowledgeAsync(Proof()));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Typed_methods_check_their_arguments()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}");
        var verifier = Verifier(handler);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => verifier.AcknowledgeSubscriptionAsync(""));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => verifier.AcknowledgePurchaseAsync("", ApiHarness.Token));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => verifier.AcknowledgePurchaseAsync("lifetime_unlock", ""));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Constructor_checks_arguments()
    {
        var options = Microsoft.Extensions.Options.Options.Create(ApiHarness.Options());
        var client = ApiHarness.Client(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}"));

        Assert.Throws<ArgumentNullException>(() => new GooglePlayVerifier(null!, options, new ListLogger<GooglePlayVerifier>()));
        Assert.Throws<ArgumentNullException>(() => new GooglePlayVerifier(client, null!, new ListLogger<GooglePlayVerifier>()));
        Assert.Throws<ArgumentNullException>(() => new GooglePlayVerifier(client, options, null!));
    }
}
