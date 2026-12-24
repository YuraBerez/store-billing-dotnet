using System.Net;
using Microsoft.Extensions.Time.Testing;
using StoreBilling.Paddle.Tests.Fakes;
using static StoreBilling.Paddle.Tests.Fakes.PaddleApi;

namespace StoreBilling.Paddle.Tests;

public sealed class PaddleVerifierTests
{
    private static PurchaseProof Proof(string token, string productId = "") => new(Store.Paddle, productId, token);

    private static FakePaddleHandler Routes(
        string? subscription = null,
        string? transaction = null,
        string? adjustments = null,
        string? completed = null) =>
        FakePaddleHandler.Routes(
            ($"/subscriptions/{SubscriptionId}", Data(subscription ?? Subscription())),
            ($"/transactions/{TransactionId}", Data(transaction ?? Transaction())),
            ("/transactions?", completed ?? List(false, Transaction())),
            ("/adjustments", adjustments ?? List(false)));

    // Subscriptions

    [Fact]
    public async Task Subscription_by_id_reads_one_object_and_maps_it()
    {
        var handler = Routes();

        var snapshot = await Verifier(handler).VerifySubscriptionAsync(Proof(SubscriptionId));

        Assert.Equal(SubscriptionStatus.Active, snapshot.Status);
        Assert.Equal(Token, snapshot.AccountToken);
        Assert.Equal(StoreEnvironment.Sandbox, snapshot.Environment);
        Assert.Equal(PaddleWebhook.Now, snapshot.ObservedAt);
        Assert.Equal([$"/subscriptions/{SubscriptionId}"], handler.Requests.Select(r => r.Target));
    }

    [Fact]
    public async Task Production_registration_reports_production()
    {
        var snapshot = await Verifier(Routes(), Options(StoreEnvironment.Production)).VerifySubscriptionAsync(Proof(SubscriptionId));

        Assert.Equal(StoreEnvironment.Production, snapshot.Environment);
    }

    [Fact]
    public async Task Subscription_by_transaction_resolves_the_subscription_and_keeps_the_subscription_token()
    {
        var handler = Routes(transaction: Transaction(subscriptionId: SubscriptionId, customToken: Token));

        var snapshot = await Verifier(handler).VerifySubscriptionAsync(Proof(TransactionId));

        Assert.Equal(Token, snapshot.AccountToken);
        Assert.Equal(TransactionId, snapshot.LatestTransactionId);
        Assert.Equal([$"/transactions/{TransactionId}", $"/subscriptions/{SubscriptionId}"], handler.Requests.Select(r => r.Target));
    }

    [Fact]
    public async Task A_token_that_differs_between_subscription_and_transaction_is_a_conflict_with_no_token()
    {
        var log = new ListLogger<PaddleVerifier>();
        var handler = Routes(transaction: Transaction(subscriptionId: SubscriptionId, customToken: OtherToken));

        var snapshot = await Verifier(handler, logger: log).VerifySubscriptionAsync(Proof(TransactionId));

        Assert.Null(snapshot.AccountToken); // fail closed: no token, no grant
        var entry = Assert.Single(log.Entries);
        Assert.Equal(3001, entry.EventId.Id);
        Assert.DoesNotContain(Token, entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherToken, entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_that_only_the_transaction_has_is_not_used()
    {
        var log = new ListLogger<PaddleVerifier>();
        var handler = Routes(
            subscription: Subscription(customToken: null),
            transaction: Transaction(subscriptionId: SubscriptionId, customToken: OtherToken));

        var snapshot = await Verifier(handler, logger: log).VerifySubscriptionAsync(Proof(TransactionId));

        Assert.Null(snapshot.AccountToken);
        Assert.Equal(3002, Assert.Single(log.Entries).EventId.Id);
    }

    [Fact]
    public async Task Every_entry_point_gives_the_same_token_for_the_same_subscription()
    {
        var withTxn = Routes(transaction: Transaction(subscriptionId: SubscriptionId));
        var byTxn = await Verifier(withTxn).VerifySubscriptionAsync(Proof(TransactionId));
        var bySub = await Verifier(Routes()).VerifySubscriptionAsync(Proof(SubscriptionId));
        var listed = await OnlyAsync(Verifier(FakePaddleHandler.Routes(("/subscriptions?", List(false, Subscription())))).ListSubscriptionsAsync(new PaddleSubscriptionQuery()));

        Assert.Equal(Token, byTxn.AccountToken);
        Assert.Equal(Token, bySub.AccountToken);
        Assert.Equal(Token, listed.AccountToken);
    }

    [Fact]
    public async Task A_token_in_the_other_place_of_the_listed_subscription_is_not_read()
    {
        var listed = await OnlyAsync(Verifier(FakePaddleHandler.Routes(("/subscriptions?", List(false, Subscription(customToken: null))))).ListSubscriptionsAsync(new PaddleSubscriptionQuery()));

        Assert.Null(listed.AccountToken);
    }

    [Fact]
    public async Task Transaction_of_a_one_time_purchase_is_not_a_subscription_proof()
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(Routes()).VerifySubscriptionAsync(Proof(TransactionId)));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Fact]
    public async Task No_token_means_no_account_token()
    {
        var snapshot = await Verifier(Routes(subscription: Subscription(customToken: null))).VerifySubscriptionAsync(Proof(SubscriptionId));

        Assert.Null(snapshot.AccountToken);
    }

    [Fact]
    public async Task Custom_data_key_option_is_used()
    {
        var options = Options();
        options.AccountTokenCustomDataKey = "user_ref";

        var snapshot = await Verifier(Routes(subscription: Subscription(customToken: OtherToken, customKey: "user_ref")), options).VerifySubscriptionAsync(Proof(SubscriptionId));
        var ignored = await Verifier(Routes(), options).VerifySubscriptionAsync(Proof(SubscriptionId));

        Assert.Equal(OtherToken, snapshot.AccountToken);
        Assert.Null(ignored.AccountToken); // the default key is not read when another key is set
    }

    [Theory]
    [InlineData(ProductId)]
    [InlineData(PriceId)]
    [InlineData("")]
    public async Task Product_check_accepts_the_product_the_price_or_nothing(string productId)
    {
        var snapshot = await Verifier(Routes()).VerifySubscriptionAsync(Proof(SubscriptionId, productId));

        Assert.Equal(SubscriptionId, snapshot.SubscriptionId);
    }

    [Fact]
    public async Task Product_mismatch_is_rejected_for_subscriptions_and_purchases()
    {
        var sub = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(Routes()).VerifySubscriptionAsync(Proof(SubscriptionId, "pro_01hv8x4k2n3p5q6r7s8t9v0w9z")));
        var one = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(Routes()).VerifyPurchaseAsync(Proof(TransactionId, "pro_01hv8x4k2n3p5q6r7s8t9v0w9z")));

        Assert.Equal(VerificationFailure.ProductMismatch, sub.Failure);
        Assert.Equal(VerificationFailure.ProductMismatch, one.Failure);
    }

    [Fact]
    public async Task Observed_at_is_the_clock_before_the_state_call()
    {
        var clock = new FakeTimeProvider(PaddleWebhook.Now);
        var handler = Routes();
        handler.OnRequest = _ => clock.Advance(TimeSpan.FromSeconds(7));

        var snapshot = await Verifier(handler, timeProvider: clock).VerifySubscriptionAsync(Proof(SubscriptionId));

        Assert.Equal(PaddleWebhook.Now, snapshot.ObservedAt);
    }

    [Fact]
    public async Task Canceled_subscription_without_a_refund_is_expired_and_reads_the_latest_transaction()
    {
        var handler = Routes(subscription: Subscription("canceled", period: false, canceledAt: "2026-12-10T00:00:00Z"));

        var snapshot = await Verifier(handler).VerifySubscriptionAsync(Proof(SubscriptionId));

        Assert.Equal(SubscriptionStatus.Expired, snapshot.Status);
        Assert.Equal(TransactionId, snapshot.LatestTransactionId);
        Assert.Equal(
            [
                $"/subscriptions/{SubscriptionId}",
                $"/transactions?subscription_id={SubscriptionId}&status=completed&per_page=30&order_by=id[DESC]",
                $"/adjustments?transaction_id={TransactionId}&per_page=50",
            ],
            handler.Requests.Select(r => r.Target));
    }

    [Theory]
    [InlineData("refund", "full", "approved", SubscriptionStatus.Refunded)]
    [InlineData("chargeback", "full", "approved", SubscriptionStatus.Revoked)]
    [InlineData("refund", "partial", "approved", SubscriptionStatus.Expired)]
    [InlineData("refund", "full", "pending_approval", SubscriptionStatus.Expired)]
    [InlineData("refund", "full", "rejected", SubscriptionStatus.Expired)]
    [InlineData("credit", "full", "approved", SubscriptionStatus.Expired)]
    [InlineData("chargeback_warning", "full", "approved", SubscriptionStatus.Expired)]
    public async Task Canceled_subscription_follows_the_adjustments_of_its_last_transaction(string action, string type, string status, SubscriptionStatus expected)
    {
        var handler = Routes(
            subscription: Subscription("canceled", period: false),
            adjustments: List(false, Adjustment(action, type, status)));

        var snapshot = await Verifier(handler).VerifySubscriptionAsync(Proof(SubscriptionId));

        Assert.Equal(expected, snapshot.Status);
    }

    [Fact]
    public async Task A_refund_of_a_live_subscription_changes_nothing_and_reads_no_adjustment()
    {
        var handler = Routes(adjustments: List(false, Adjustment()));

        var snapshot = await Verifier(handler).VerifySubscriptionAsync(Proof(SubscriptionId));

        Assert.Equal(SubscriptionStatus.Active, snapshot.Status);
        Assert.DoesNotContain(handler.Requests, r => r.Uri.AbsolutePath.StartsWith("/adjustments", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Adjustments_are_paged_until_a_full_refund_is_found()
    {
        var page2 = "adj_01hv8x4k2n3p5q6r7s8t9v0w2a";
        var handler = new FakePaddleHandler((request, _) =>
        {
            var target = request.RequestUri!.AbsolutePath + Uri.UnescapeDataString(request.RequestUri.Query);
            var json = target.StartsWith("/subscriptions/", StringComparison.Ordinal) ? Data(Subscription("canceled", period: false))
                : target.StartsWith("/transactions?", StringComparison.Ordinal) ? List(false, Transaction())
                : target.Contains("after=" + page2, StringComparison.Ordinal) ? List(false, Adjustment())
                : List(true, Adjustment("credit", id: page2));
            return Task.FromResult(FakePaddleHandler.Json(HttpStatusCode.OK, json));
        });

        var snapshot = await Verifier(handler).VerifySubscriptionAsync(Proof(SubscriptionId));

        Assert.Equal(SubscriptionStatus.Refunded, snapshot.Status);
        Assert.Equal(4, handler.Requests.Count);
    }

    [Fact]
    public async Task Canceled_subscription_without_a_transaction_is_expired()
    {
        var handler = Routes(subscription: Subscription("canceled", period: false), completed: List(false));

        var snapshot = await Verifier(handler).VerifySubscriptionAsync(Proof(SubscriptionId));

        Assert.Equal(SubscriptionStatus.Expired, snapshot.Status);
        Assert.Null(snapshot.LatestTransactionId);
    }

    // Purchases

    [Fact]
    public async Task One_time_transaction_is_a_purchase()
    {
        var handler = Routes();

        var snapshot = await Verifier(handler).VerifyPurchaseAsync(Proof(TransactionId));

        Assert.Equal(PurchaseState.Purchased, snapshot.State);
        Assert.Equal(TransactionId, snapshot.TransactionId);
        Assert.Equal(Token, snapshot.AccountToken);
        Assert.Equal(PaddleWebhook.Now, snapshot.ObservedAt);
        Assert.Equal([$"/transactions/{TransactionId}", $"/adjustments?transaction_id={TransactionId}&per_page=50"], handler.Requests.Select(r => r.Target));
    }

    [Theory]
    [InlineData("refund", "full", "approved", PurchaseState.Refunded)]
    [InlineData("chargeback", "full", "approved", PurchaseState.Refunded)]
    [InlineData("refund", "partial", "approved", PurchaseState.Purchased)]
    [InlineData("refund", "full", "pending_approval", PurchaseState.Purchased)]
    [InlineData("refund", "full", "rejected", PurchaseState.Purchased)]
    [InlineData("refund", "full", "reversed", PurchaseState.Purchased)]
    public async Task Purchase_follows_its_adjustments(string action, string type, string status, PurchaseState expected)
    {
        var snapshot = await Verifier(Routes(adjustments: List(false, Adjustment(action, type, status)))).VerifyPurchaseAsync(Proof(TransactionId));

        Assert.Equal(expected, snapshot.State);
    }

    [Fact]
    public async Task A_transaction_that_is_not_completed_reads_no_adjustment()
    {
        var handler = Routes(transaction: Transaction("paid"));

        var snapshot = await Verifier(handler).VerifyPurchaseAsync(Proof(TransactionId));

        Assert.Equal(PurchaseState.Pending, snapshot.State);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Transaction_of_a_subscription_is_not_a_purchase_proof()
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(
            () => Verifier(Routes(transaction: Transaction(subscriptionId: SubscriptionId))).VerifyPurchaseAsync(Proof(TransactionId)));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    // Proof checks

    [Theory]
    [InlineData("")]
    [InlineData("pro_01hv8x4k2n3p5q6r7s8t9v0w1x")]
    [InlineData("sub_")]
    [InlineData("sub 1")]
    [InlineData("../sub_01hv8x4k2n3p5q6r7s8t9v0w1x")]
    public async Task Bad_tokens_are_malformed_and_make_no_request(string token)
    {
        var handler = Routes();
        var verifier = Verifier(handler);

        var sub = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifySubscriptionAsync(Proof(token)));
        var one = await Assert.ThrowsAsync<SignatureVerificationException>(() => verifier.VerifyPurchaseAsync(Proof(token)));

        Assert.Equal(VerificationFailure.MalformedData, sub.Failure);
        Assert.Equal(VerificationFailure.MalformedData, one.Failure);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_subscription_id_is_not_a_purchase_proof()
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => Verifier(Routes()).VerifyPurchaseAsync(Proof(SubscriptionId)));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Fact]
    public async Task Proof_of_another_store_is_a_configuration_error()
    {
        var verifier = Verifier(Routes());
        var other = new PurchaseProof(Store.Stripe, "", SubscriptionId);

        await Assert.ThrowsAsync<StoreConfigurationException>(() => verifier.VerifySubscriptionAsync(other));
        await Assert.ThrowsAsync<StoreConfigurationException>(() => verifier.VerifyPurchaseAsync(other));
        await Assert.ThrowsAsync<StoreConfigurationException>(() => verifier.AcknowledgeAsync(other));
        await Assert.ThrowsAsync<ArgumentNullException>(() => verifier.VerifySubscriptionAsync(null!));
    }

    [Fact]
    public async Task Acknowledge_does_nothing()
    {
        var handler = Routes();

        await Verifier(handler).AcknowledgeAsync(Proof(SubscriptionId));

        Assert.Empty(handler.Requests);
        Assert.Equal(Store.Paddle, Verifier(handler).Store);
    }

    [Fact]
    public async Task Api_errors_pass_through()
    {
        var handler = FakePaddleHandler.Always(FakePaddleHandler.Error(HttpStatusCode.NotFound, "not_found"));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => Verifier(handler).VerifySubscriptionAsync(Proof(SubscriptionId)));

        Assert.Equal(404, e.StatusCode);
    }

    [Fact]
    public void Missing_environment_is_a_configuration_error()
    {
        var options = Options();
        options.Environment = null;

        Assert.Throws<StoreConfigurationException>(() => Verifier(Routes(), options));
        Assert.Throws<ArgumentNullException>(() => new PaddleVerifier(Client(Routes()), Microsoft.Extensions.Options.Options.Create(Options()), null!));
    }

    // Reconciliation

    [Fact]
    public async Task List_subscriptions_pages_and_maps_each_one()
    {
        var second = "sub_01hv8x4k2n3p5q6r7s8t9v0w2b";
        var handler = new FakePaddleHandler((request, _) =>
        {
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            var json = query.Contains("after=" + SubscriptionId, StringComparison.Ordinal)
                ? List(false, Subscription("past_due", id: second))
                : List(true, Subscription());
            return Task.FromResult(FakePaddleHandler.Json(HttpStatusCode.OK, json));
        });

        var snapshots = new List<SubscriptionSnapshot>();
        await foreach (var snapshot in Verifier(handler).ListSubscriptionsAsync(new PaddleSubscriptionQuery { Status = "active" }))
        {
            snapshots.Add(snapshot);
        }

        Assert.Equal([SubscriptionId, second], snapshots.Select(s => s.SubscriptionId));
        Assert.Equal([SubscriptionStatus.Active, SubscriptionStatus.OnHold], snapshots.Select(s => s.Status));
        Assert.All(snapshots, s => Assert.Equal(PaddleWebhook.Now, s.ObservedAt));
        Assert.Equal(2, handler.Requests.Count);
        await Assert.ThrowsAsync<ArgumentNullException>(async () =>
        {
            await foreach (var unused in Verifier(handler).ListSubscriptionsAsync(null!))
            {
            }
        });
    }

    private static async Task<T> OnlyAsync<T>(IAsyncEnumerable<T> source)
    {
        var all = new List<T>();
        await foreach (var item in source)
        {
            all.Add(item);
        }

        return Assert.Single(all);
    }
}
