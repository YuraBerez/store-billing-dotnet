using Microsoft.Extensions.DependencyInjection;
using StoreBilling.Entitlements;
using StoreBilling.Stripe.Tests.Fakes;
using static StoreBilling.Stripe.Tests.Fakes.StripeApi;

namespace StoreBilling.Stripe.Tests.Entitlements;

/// <summary>Stripe snapshots fit the entitlements package without a change there (plan section 8).</summary>
public sealed class StripeEntitlementsFitTests
{
    private static readonly EntitlementSubject Subject = new("user", "user-0001");

    private static ServiceProvider Provider()
    {
        var services = new ServiceCollection();
        services.AddStoreBilling().AddEntitlements(e => e
            .AddFeature("export")
            .AddEntitlement("premium", "export")
            .MapProduct(new ProductRef { Store = Store.Stripe, ProductId = ProductId, PlanId = PriceId }, "premium")
            .UseInMemoryStore());
        return services.BuildServiceProvider();
    }

    private static async Task<PurchaseSnapshot> PurchaseAsync(bool fullyRefunded)
    {
        var handler = FakeStripeHandler.Routes(
            ("/v1/payment_intents/", PaymentIntent(
                latestCharge: Charge(amountRefunded: fullyRefunded ? 1999 : 0, refunded: fullyRefunded),
                metadata: $$"""{"account_token":"{{MetadataToken}}","product_id":"{{ProductId}}","price_id":"{{PriceId}}"}""")));
        return await Verifier(handler).VerifyPurchaseAsync(new PurchaseProof(Store.Stripe, "", PaymentIntentId));
    }

    [Fact]
    public async Task One_time_purchase_grants_by_price_under_the_payment_intent_key()
    {
        await using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IEntitlementService>();

        var result = await service.ApplyAsync(await PurchaseAsync(fullyRefunded: false), Subject, MetadataToken, default);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Equal(PaymentIntentId, result.Grant!.StoreKey);
        Assert.Equal(Store.Stripe, result.Grant.Store);
        Assert.True(await service.HasEntitlementAsync(Subject, "premium"));
    }

    [Fact]
    public async Task Full_refund_of_a_one_time_purchase_ends_access()
    {
        await using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IEntitlementService>();
        await service.ApplyAsync(await PurchaseAsync(fullyRefunded: false), Subject, MetadataToken, default);

        var refund = await PurchaseAsync(fullyRefunded: true);
        var result = await service.RefreshAsync(refund with { ObservedAt = refund.ObservedAt!.Value.AddSeconds(1) }, default);

        Assert.Equal(PaymentIntentId, result.Grant!.StoreKey);
        Assert.False(await service.HasEntitlementAsync(Subject, "premium"));
    }

    [Fact]
    public async Task Other_account_token_is_not_bound()
    {
        await using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IEntitlementService>();

        var result = await service.ApplyAsync(await PurchaseAsync(fullyRefunded: false), Subject, ReferenceToken, default);

        Assert.NotEqual(ApplyOutcome.Applied, result.Outcome);
        Assert.False(await service.HasEntitlementAsync(Subject, "premium"));
    }
}
