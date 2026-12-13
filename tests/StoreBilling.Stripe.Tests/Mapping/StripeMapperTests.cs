using System.Text.Json;
using StoreBilling.Stripe.Serialization;
using static StoreBilling.Stripe.Tests.Fakes.StripeApi;

namespace StoreBilling.Stripe.Tests.Mapping;

public sealed class StripeMapperTests
{
    private static StripeSubscription Sub(string json) => JsonSerializer.Deserialize(json, StripeJsonContext.Default.StripeSubscription)!;

    private static StripePaymentIntent Pi(string json) => JsonSerializer.Deserialize(json, StripeJsonContext.Default.StripePaymentIntent)!;

    private static StripeCheckoutSession Cs(string json) => JsonSerializer.Deserialize(json, StripeJsonContext.Default.StripeCheckoutSession)!;

    private static IReadOnlyList<StripeDispute> Dp(params string[] statuses) =>
        JsonSerializer.Deserialize(Disputes(statuses), StripeJsonContext.Default.StripeListStripeDispute)!.Data!;

    [Theory]
    [InlineData("incomplete", SubscriptionStatus.Pending)]
    [InlineData("incomplete_expired", SubscriptionStatus.Expired)]
    [InlineData("trialing", SubscriptionStatus.Active)]
    [InlineData("active", SubscriptionStatus.Active)]
    [InlineData("unpaid", SubscriptionStatus.OnHold)]
    [InlineData("paused", SubscriptionStatus.Paused)]
    [InlineData("canceled", SubscriptionStatus.Expired)]
    [InlineData("a_future_status", SubscriptionStatus.Unknown)]
    public void Subscription_status(string status, SubscriptionStatus expected)
    {
        Assert.Equal(expected, StripeMapper.ToSubscription(Sub(Subscription(status)), null).Status);
    }

    [Fact]
    public void Past_due_with_a_planned_retry_is_a_grace_period_until_the_retry()
    {
        var retry = PeriodEnd + 86_400;

        var snapshot = StripeMapper.ToSubscription(Sub(Subscription("past_due", latestInvoice: Invoice(retry.ToString(System.Globalization.CultureInfo.InvariantCulture)))), null);

        Assert.Equal(SubscriptionStatus.GracePeriod, snapshot.Status);
        Assert.Equal(At(retry), snapshot.GracePeriodEndsAt);
        Assert.True(snapshot.GrantsAccess(At(retry - 1)));
        Assert.False(snapshot.GrantsAccess(At(retry)));
    }

    [Fact]
    public void Past_due_without_a_planned_retry_is_on_hold()
    {
        var snapshot = StripeMapper.ToSubscription(Sub(Subscription("past_due", latestInvoice: Invoice("null"))), null);

        Assert.Equal(SubscriptionStatus.OnHold, snapshot.Status);
        Assert.Null(snapshot.GracePeriodEndsAt);
    }

    [Fact]
    public void Past_due_with_send_invoice_is_on_hold()
    {
        var snapshot = StripeMapper.ToSubscription(
            Sub(Subscription("past_due", collectionMethod: "send_invoice", latestInvoice: Invoice($"{PeriodEnd + 10}", "send_invoice"))), null);

        Assert.Equal(SubscriptionStatus.OnHold, snapshot.Status);
        Assert.Null(snapshot.GracePeriodEndsAt);
    }

    [Fact]
    public void Past_due_with_an_unexpanded_invoice_is_on_hold()
    {
        Assert.Equal(SubscriptionStatus.OnHold, StripeMapper.ToSubscription(Sub(Subscription("past_due", latestInvoice: $"\"{InvoiceId}\"")), null).Status);
    }

    [Fact]
    public void Active_subscription_maps_every_field()
    {
        var snapshot = StripeMapper.ToSubscription(Sub(Subscription(livemode: true)), "token-1");

        Assert.Equal(Store.Stripe, snapshot.Store);
        Assert.Equal(StoreEnvironment.Production, snapshot.Environment);
        Assert.Equal(SubscriptionId, snapshot.SubscriptionId);
        Assert.Equal(InvoiceId, snapshot.LatestTransactionId);
        Assert.Null(snapshot.LinkedPurchaseToken);
        Assert.Equal([ProductId], snapshot.ProductIds);
        Assert.Equal(At(Start), snapshot.StartedAt);
        Assert.Equal(At(PeriodEnd), snapshot.ExpiresAt);
        Assert.True(snapshot.AutoRenews);
        Assert.Null(snapshot.RenewalProductId);
        Assert.Equal(OfferType.None, snapshot.OfferType);
        Assert.Equal(9.99m, snapshot.Price);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Equal("token-1", snapshot.AccountToken);
        Assert.Equal(Ownership.Purchased, snapshot.Ownership);
        Assert.True(snapshot.IsAcknowledged);
        Assert.Equal(RevocationReason.None, snapshot.RevocationReason);
        Assert.Null(snapshot.ObservedAt);
        var item = Assert.Single(snapshot.LineItems);
        Assert.Equal(ProductId, item.ProductId);
        Assert.Equal(PriceId, item.PlanId);
        Assert.Equal(1, item.Quantity);
        Assert.Equal(At(PeriodEnd), item.ExpiresAt);
        Assert.Null(item.OfferId);
    }

    [Fact]
    public void Test_mode_is_sandbox()
    {
        Assert.Equal(StoreEnvironment.Sandbox, StripeMapper.ToSubscription(Sub(Subscription(livemode: false)), null).Environment);
    }

    [Fact]
    public void Multi_item_subscription_has_per_item_periods_and_no_single_price()
    {
        var items = Item() + "," + Item(price: "price_1QaBcD2eFgH3iJ4z", product: "prod_QaBcD2eFgH3iJ4z", periodEnd: PeriodEnd + 500, quantity: 3);

        var snapshot = StripeMapper.ToSubscription(Sub(Subscription(items: items)), null);

        Assert.Equal(2, snapshot.LineItems.Count);
        Assert.Equal(At(PeriodEnd), snapshot.LineItems[0].ExpiresAt);
        Assert.Equal(At(PeriodEnd + 500), snapshot.LineItems[1].ExpiresAt);
        Assert.Equal(3, snapshot.LineItems[1].Quantity);
        Assert.Equal("price_1QaBcD2eFgH3iJ4z", snapshot.LineItems[1].PlanId);
        Assert.Equal(At(PeriodEnd + 500), snapshot.ExpiresAt);
        Assert.Equal([ProductId, "prod_QaBcD2eFgH3iJ4z"], snapshot.ProductIds);
        Assert.Null(snapshot.Price);
        Assert.Null(snapshot.Currency);
    }

    [Fact]
    public void Two_prices_of_one_product_give_one_product_id()
    {
        var items = Item() + "," + Item(price: "price_1QaBcD2eFgH3iJ4z");

        Assert.Equal([ProductId], StripeMapper.ToSubscription(Sub(Subscription(items: items)), null).ProductIds);
    }

    [Fact]
    public void Price_is_unit_amount_times_quantity()
    {
        Assert.Equal(29.97m, StripeMapper.ToSubscription(Sub(Subscription(items: Item(quantity: 3))), null).Price);
    }

    [Fact]
    public void Usage_based_price_has_no_amount()
    {
        Assert.Null(StripeMapper.ToSubscription(Sub(Subscription(items: Item(unitAmount: "null"))), null).Price);
    }

    [Theory]
    [InlineData("jpy", 999, "999")]
    [InlineData("krw", 999, "999")]
    [InlineData("usd", 999, "9.99")]
    [InlineData("isk", 50000, "500")]
    [InlineData("ugx", 50000, "500")]
    [InlineData("huf", 1045, "10.45")]
    [InlineData("kwd", 5120, "5.12")]
    public void Currency_minor_units(string currency, long amount, string expected)
    {
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), StripeMapper.ToMajorUnits(amount, currency));
    }

    [Fact]
    public void Zero_decimal_subscription_price()
    {
        var snapshot = StripeMapper.ToSubscription(Sub(Subscription(items: Item(unitAmount: "1200", currency: "jpy"))), null);

        Assert.Equal(1200m, snapshot.Price);
        Assert.Equal("JPY", snapshot.Currency);
    }

    [Fact]
    public void Trial_is_introductory_and_lasts_until_the_trial_end()
    {
        var trialEnd = PeriodEnd + 7 * 86_400;

        var snapshot = StripeMapper.ToSubscription(Sub(Subscription("trialing", trialEnd: $"{trialEnd}")), null);

        Assert.Equal(SubscriptionStatus.Active, snapshot.Status);
        Assert.Equal(OfferType.Introductory, snapshot.OfferType);
        Assert.True(snapshot.IsFreeTrial);
        Assert.Equal(At(trialEnd), snapshot.ExpiresAt);
    }

    [Fact]
    public void A_discount_is_promotional()
    {
        var snapshot = StripeMapper.ToSubscription(Sub(Subscription(discounts: "[\"di_1QaBcD2eFgH3iJ4k\"]")), null);

        Assert.Equal(OfferType.Promotional, snapshot.OfferType);
        Assert.False(snapshot.IsFreeTrial);
    }

    [Fact]
    public void Cancel_at_period_end_stays_active_without_auto_renew()
    {
        var snapshot = StripeMapper.ToSubscription(Sub(Subscription(cancelAtPeriodEnd: true)), null);

        Assert.Equal(SubscriptionStatus.Active, snapshot.Status);
        Assert.False(snapshot.AutoRenews);
        Assert.True(snapshot.GrantsAccess(At(PeriodEnd - 1)));
    }

    [Fact]
    public void Cancel_at_turns_auto_renew_off()
    {
        Assert.False(StripeMapper.ToSubscription(Sub(Subscription(cancelAt: $"{PeriodEnd}")), null).AutoRenews);
    }

    [Fact]
    public void Ended_subscription_expires_at_its_end_and_does_not_renew()
    {
        var snapshot = StripeMapper.ToSubscription(Sub(Subscription("canceled", endedAt: $"{Start + 100}")), null);

        Assert.Equal(At(Start + 100), snapshot.ExpiresAt);
        Assert.False(snapshot.AutoRenews);
        Assert.False(snapshot.GrantsAccess(At(Start + 50)));
    }

    [Fact]
    public void Item_without_a_product_is_skipped()
    {
        var snapshot = StripeMapper.ToSubscription(Sub(Subscription(items: """{"id":"si_x","price":null}""")), null);

        Assert.Empty(snapshot.LineItems);
        Assert.Empty(snapshot.ProductIds);
        Assert.Null(snapshot.ExpiresAt);
    }

    [Fact]
    public void Subscription_without_an_id_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => StripeMapper.ToSubscription(new StripeSubscription(), null));
    }

    [Theory]
    [InlineData("requires_payment_method", PurchaseState.Pending)]
    [InlineData("requires_confirmation", PurchaseState.Pending)]
    [InlineData("requires_action", PurchaseState.Pending)]
    [InlineData("requires_capture", PurchaseState.Pending)]
    [InlineData("processing", PurchaseState.Pending)]
    [InlineData("canceled", PurchaseState.Canceled)]
    [InlineData("succeeded", PurchaseState.Purchased)]
    [InlineData("a_future_status", PurchaseState.Unknown)]
    public void Payment_state(string status, PurchaseState expected)
    {
        Assert.Equal(expected, StripeMapper.ToPurchase(Pi(PaymentIntent(status)), null, null, null).State);
    }

    [Fact]
    public void Partial_refund_stays_purchased()
    {
        Assert.Equal(PurchaseState.Purchased, StripeMapper.ToPurchase(Pi(PaymentIntent(latestCharge: Charge(amountRefunded: 500))), null, null, null).State);
    }

    [Theory]
    [InlineData(1999, false)]
    [InlineData(0, true)]
    public void Full_refund_is_refunded(long amountRefunded, bool refundedFlag)
    {
        var pi = Pi(PaymentIntent(latestCharge: Charge(amountRefunded: amountRefunded, refunded: refundedFlag)));

        Assert.Equal(PurchaseState.Refunded, StripeMapper.ToPurchase(pi, null, null, null).State);
    }

    [Fact]
    public void Lost_dispute_is_refunded_and_open_dispute_stays_purchased()
    {
        var pi = Pi(PaymentIntent(latestCharge: Charge(disputed: true)));

        Assert.Equal(PurchaseState.Refunded, StripeMapper.ToPurchase(pi, null, Dp("lost"), null).State);
        Assert.Equal(PurchaseState.Purchased, StripeMapper.ToPurchase(pi, null, Dp("needs_response"), null).State);
        Assert.Equal(PurchaseState.Purchased, StripeMapper.ToPurchase(pi, null, Dp("won"), null).State);
    }

    [Fact]
    public void Purchase_is_keyed_by_the_payment_intent_with_session_line_items()
    {
        var snapshot = StripeMapper.ToPurchase(
            Pi(PaymentIntent(livemode: true)),
            Cs(Session("payment", subscription: "null", paymentIntent: $"\"{PaymentIntentId}\"", lineItems: LineItem(quantity: 2))),
            null,
            "token-1");

        Assert.Equal(Store.Stripe, snapshot.Store);
        Assert.Equal(StoreEnvironment.Production, snapshot.Environment);
        Assert.Equal(PaymentIntentId, snapshot.TransactionId);
        Assert.Null(snapshot.PurchaseToken);
        Assert.Equal(At(Start + 5), snapshot.PurchasedAt);
        Assert.Equal("token-1", snapshot.AccountToken);
        Assert.True(snapshot.IsAcknowledged);
        Assert.Equal(Ownership.Purchased, snapshot.Ownership);
        var item = Assert.Single(snapshot.LineItems);
        Assert.Equal((ProductId, PriceId, 2), (item.ProductId, item.PlanId, item.Quantity));
    }

    [Fact]
    public void Bare_payment_intent_takes_its_item_from_the_metadata()
    {
        var pi = Pi(PaymentIntent(metadata: $$"""{"product_id":"{{ProductId}}","price_id":"{{PriceId}}"}"""));

        var item = Assert.Single(StripeMapper.ToPurchase(pi, null, null, null).LineItems);

        Assert.Equal((ProductId, PriceId), (item.ProductId, item.PlanId));
    }

    [Fact]
    public void Bare_payment_intent_without_metadata_has_no_items()
    {
        Assert.Empty(StripeMapper.ToPurchase(Pi(PaymentIntent()), null, null, null).LineItems);
    }

    [Fact]
    public void Pending_payment_has_no_purchase_time()
    {
        Assert.Null(StripeMapper.ToPurchase(Pi(PaymentIntent("processing")), null, null, null).PurchasedAt);
    }

    [Theory]
    [InlineData("complete", "no_payment_required", PurchaseState.Purchased)]
    [InlineData("complete", "unpaid", PurchaseState.Pending)]
    [InlineData("open", "unpaid", PurchaseState.Pending)]
    [InlineData("expired", "unpaid", PurchaseState.Canceled)]
    public void Session_without_a_payment_intent_is_keyed_by_the_session(string status, string paymentStatus, PurchaseState expected)
    {
        var snapshot = StripeMapper.ToPurchase(null, Cs(Session("payment", status, paymentStatus, subscription: "null")), null, null);

        Assert.Equal(TestSessionId, snapshot.TransactionId);
        Assert.Equal(expected, snapshot.State);
        Assert.Null(snapshot.PurchasedAt);
    }

    [Fact]
    public void Purchase_without_any_id_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => StripeMapper.ToPurchase(null, null, null, null));
    }

    [Fact]
    public void Raw_models_do_not_print_personal_fields()
    {
        var session = Cs(Session(clientReferenceId: ReferenceToken));
        var subscription = Sub(Subscription(metadata: Metadata(MetadataToken)));
        var paymentIntent = Pi(PaymentIntent(metadata: Metadata(MetadataToken)));

        Assert.DoesNotContain(ReferenceToken, session.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(MetadataToken, subscription.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(CustomerId, subscription.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(MetadataToken, paymentIntent.ToString(), StringComparison.Ordinal);
    }
}
