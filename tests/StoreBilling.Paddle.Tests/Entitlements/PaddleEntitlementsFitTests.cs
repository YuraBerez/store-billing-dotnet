using Microsoft.Extensions.DependencyInjection;
using StoreBilling.Entitlements;
using StoreBilling.Paddle.Tests.Fakes;
using static StoreBilling.Paddle.Tests.Fakes.PaddleApi;

namespace StoreBilling.Paddle.Tests.Entitlements;

/// <summary>Paddle snapshots fit the entitlements package without a change there (as the Stripe ones do).</summary>
public sealed class PaddleEntitlementsFitTests
{
    private static readonly EntitlementSubject Subject = new("user", "user-0001");

    private static ServiceProvider Provider()
    {
        var services = new ServiceCollection();
        services.AddStoreBilling().AddEntitlements(e => e
            .AddFeature("export")
            .AddEntitlement("premium", "export")
            .MapProduct(new ProductRef { Store = Store.Paddle, ProductId = ProductId, PlanId = PriceId }, "premium")
            .UseInMemoryStore());
        return services.BuildServiceProvider();
    }

    private static Task<PurchaseSnapshot> PurchaseAsync(bool refunded)
    {
        var handler = FakePaddleHandler.Routes(
            ($"/transactions/{TransactionId}", Data(Transaction())),
            ("/adjustments", refunded ? List(false, Adjustment()) : List(false)));
        return Verifier(handler).VerifyPurchaseAsync(new PurchaseProof(Store.Paddle, "", TransactionId));
    }

    private static Task<SubscriptionSnapshot> SubscriptionAsync(string status, string? scheduled = null, string? adjustment = null)
    {
        var handler = FakePaddleHandler.Routes(
            ($"/subscriptions/{SubscriptionId}", Data(Subscription(status, scheduled: scheduled, period: status is not ("canceled" or "paused"), pausedAt: status == "paused" ? "2026-12-04T12:00:00Z" : null))),
            ("/transactions?", List(false, Transaction())),
            ("/adjustments", adjustment is null ? List(false) : List(false, adjustment)));
        return Verifier(handler, timeProvider: new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Start.AddDays(1)))
            .VerifySubscriptionAsync(new PurchaseProof(Store.Paddle, "", SubscriptionId));
    }

    [Fact]
    public async Task One_time_purchase_grants_by_price_under_the_transaction_key()
    {
        await using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IEntitlementService>();

        var result = await service.ApplyAsync(await PurchaseAsync(refunded: false), Subject, Token, default);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Equal(TransactionId, result.Grant!.StoreKey);
        Assert.Equal(Store.Paddle, result.Grant.Store);
        Assert.True(await service.HasEntitlementAsync(Subject, "premium"));
    }

    [Fact]
    public async Task Full_refund_of_a_one_time_purchase_ends_access()
    {
        await using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IEntitlementService>();
        await service.ApplyAsync(await PurchaseAsync(refunded: false), Subject, Token, default);

        var refund = await PurchaseAsync(refunded: true);
        var result = await service.RefreshAsync(refund with { ObservedAt = refund.ObservedAt!.Value.AddSeconds(1) }, default);

        Assert.Equal(TransactionId, result.Grant!.StoreKey);
        Assert.False(await service.HasEntitlementAsync(Subject, "premium"));
    }

    [Fact]
    public async Task Subscription_grants_by_price_under_the_subscription_key()
    {
        await using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IEntitlementService>();

        var result = await service.ApplyAsync(await SubscriptionAsync("active"), Subject, Token, default);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Equal(SubscriptionId, result.Grant!.StoreKey);
        Assert.Equal(Store.Paddle, result.Grant.Store);
    }

    [Fact]
    public async Task Past_due_subscription_gives_no_access()
    {
        await using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IEntitlementService>();
        await service.ApplyAsync(await SubscriptionAsync("active"), Subject, Token, default);
        Assert.True(await service.HasEntitlementAsync(Subject, "premium"));

        var pastDue = await SubscriptionAsync("past_due");
        await service.RefreshAsync(pastDue with { ObservedAt = pastDue.ObservedAt!.Value.AddSeconds(1) }, default);

        Assert.False(await service.HasEntitlementAsync(Subject, "premium"));
    }

    [Theory]
    [InlineData("paused", null)]
    [InlineData("canceled", null)]
    [InlineData("canceled", "refund")]
    [InlineData("canceled", "chargeback")]
    public async Task A_subscription_that_is_paused_expired_refunded_or_revoked_gives_no_access(string status, string? action)
    {
        await using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IEntitlementService>();
        await service.ApplyAsync(await SubscriptionAsync("active"), Subject, Token, default);
        Assert.True(await service.HasEntitlementAsync(Subject, "premium"));

        var ended = await SubscriptionAsync(status, adjustment: action is null ? null : Adjustment(action));
        await service.RefreshAsync(ended with { ObservedAt = ended.ObservedAt!.Value.AddSeconds(1) }, default);

        Assert.False(await service.HasEntitlementAsync(Subject, "premium"));
        Assert.Equal(
            action switch { "refund" => SubscriptionStatus.Refunded, "chargeback" => SubscriptionStatus.Revoked, _ => status == "paused" ? SubscriptionStatus.Paused : SubscriptionStatus.Expired },
            ended.Status);
    }

    [Fact]
    public async Task Other_account_token_is_not_bound()
    {
        await using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IEntitlementService>();

        var result = await service.ApplyAsync(await PurchaseAsync(refunded: false), Subject, OtherToken, default);

        Assert.Equal(ApplyOutcome.AccountTokenMismatch, result.Outcome);
        Assert.False(await service.HasEntitlementAsync(Subject, "premium"));
    }
}
