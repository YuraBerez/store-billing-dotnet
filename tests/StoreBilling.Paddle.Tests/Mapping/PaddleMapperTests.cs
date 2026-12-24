using System.Text.Json;
using StoreBilling.Paddle.Tests.Fakes;
using static StoreBilling.Paddle.Tests.Fakes.PaddleApi;

namespace StoreBilling.Paddle.Tests.Mapping;

public sealed class PaddleMapperTests
{
    private static readonly JsonSerializerOptions Snake = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private static PaddleSubscription Sub(string json) => JsonSerializer.Deserialize<PaddleSubscription>(json, Snake)!;

    private static SubscriptionSnapshot Map(string json, PaddleMapper.EndKind end = PaddleMapper.EndKind.None) =>
        PaddleMapper.ToSubscription(Sub(json), StoreEnvironment.Sandbox, Token, end);

    // Status table

    [Theory]
    [InlineData("active", SubscriptionStatus.Active)]
    [InlineData("trialing", SubscriptionStatus.Active)]
    [InlineData("past_due", SubscriptionStatus.OnHold)] // Q1: no grace period, no access
    [InlineData("paused", SubscriptionStatus.Paused)]
    [InlineData("canceled", SubscriptionStatus.Expired)]
    [InlineData("something_new", SubscriptionStatus.Unknown)]
    public void Status_table(string status, SubscriptionStatus expected)
    {
        Assert.Equal(expected, Map(Subscription(status)).Status);
    }

    [Fact]
    public void Canceled_with_a_full_refund_is_refunded_and_with_a_chargeback_is_revoked()
    {
        var refunded = Map(Subscription("canceled", period: false), PaddleMapper.EndKind.Refunded);
        var revoked = Map(Subscription("canceled", period: false), PaddleMapper.EndKind.ChargedBack);

        Assert.Equal(SubscriptionStatus.Refunded, refunded.Status);
        Assert.Equal(SubscriptionStatus.Revoked, revoked.Status);
        Assert.Equal(RevocationReason.Other, revoked.RevocationReason);
        Assert.Equal(RevocationReason.None, refunded.RevocationReason);
    }

    [Fact]
    public void End_kind_does_not_change_a_live_subscription()
    {
        Assert.Equal(SubscriptionStatus.Active, Map(Subscription("active"), PaddleMapper.EndKind.Refunded).Status);
    }

    [Fact]
    public void Past_due_never_grants_access_and_has_no_grace_end()
    {
        var snapshot = Map(Subscription("past_due"));

        Assert.False(snapshot.GrantsAccess(Start.AddDays(1)));
        Assert.Null(snapshot.GracePeriodEndsAt);
        Assert.True(snapshot.AutoRenews);
    }

    // Fields

    [Fact]
    public void Active_subscription_fields()
    {
        var snapshot = Map(Subscription());

        Assert.Equal(Store.Paddle, snapshot.Store);
        Assert.Equal(StoreEnvironment.Sandbox, snapshot.Environment);
        Assert.Equal(SubscriptionId, snapshot.SubscriptionId);
        Assert.Equal([ProductId], snapshot.ProductIds);
        var item = Assert.Single(snapshot.LineItems);
        Assert.Equal(ProductId, item.ProductId);
        Assert.Equal(PriceId, item.PlanId);
        Assert.Equal(1, item.Quantity);
        Assert.Equal(Start, snapshot.StartedAt);
        Assert.Equal(PeriodEnd, snapshot.ExpiresAt);
        Assert.True(snapshot.AutoRenews);
        Assert.False(snapshot.IsFreeTrial);
        Assert.Equal(OfferType.None, snapshot.OfferType);
        Assert.Equal(Token, snapshot.AccountToken);
        Assert.Equal(Ownership.Purchased, snapshot.Ownership);
        Assert.True(snapshot.IsAcknowledged);
        Assert.True(snapshot.GrantsAccess(Start.AddDays(1)));
        Assert.False(snapshot.GrantsAccess(PeriodEnd.AddSeconds(1)));
    }

    [Fact]
    public void Trial_is_a_free_trial_that_ends_at_the_period_end()
    {
        var snapshot = Map(Subscription("trialing", items: [Item("trialing", trialEnds: "2026-12-18T10:00:00Z")]));

        Assert.True(snapshot.IsFreeTrial);
        Assert.Equal(OfferType.Introductory, snapshot.OfferType);
        Assert.Equal(SubscriptionStatus.Active, snapshot.Status);
        Assert.Equal(PeriodEnd, snapshot.ExpiresAt);
    }

    [Fact]
    public void Trial_without_a_period_uses_the_trial_end_then_the_next_bill()
    {
        var withTrial = Map(Subscription("trialing", period: false, items: [Item("trialing", trialEnds: "2026-12-18T10:00:00Z")]));
        var withNext = Map(Subscription("active", period: false, nextBilledAt: "2027-01-01T00:00:00Z"));

        Assert.Equal(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero), withTrial.ExpiresAt);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), withNext.ExpiresAt);
    }

    [Fact]
    public void Scheduled_cancel_turns_auto_renew_off_and_ends_at_the_effective_time()
    {
        var snapshot = Map(Subscription(scheduled: "cancel"));

        Assert.False(snapshot.AutoRenews);
        Assert.Equal(SubscriptionStatus.Active, snapshot.Status);
        Assert.Equal(PeriodEnd, snapshot.ExpiresAt);
    }

    [Fact]
    public void Scheduled_pause_turns_auto_renew_off_and_scheduled_resume_does_not()
    {
        Assert.False(Map(Subscription(scheduled: "pause")).AutoRenews);
        Assert.False(Map(Subscription("paused", scheduled: "resume")).AutoRenews);
    }

    [Fact]
    public void Canceled_and_paused_have_no_renewal_and_end_at_their_time()
    {
        var canceled = Map(Subscription("canceled", period: false, canceledAt: "2026-12-10T00:00:00Z"));
        var paused = Map(Subscription("paused", period: false, pausedAt: "2026-12-11T00:00:00Z"));

        Assert.False(canceled.AutoRenews);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero), canceled.ExpiresAt);
        Assert.False(canceled.GrantsAccess(Start));
        Assert.False(paused.AutoRenews);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero), paused.ExpiresAt);
    }

    [Fact]
    public void Several_items_give_one_line_item_each_and_no_price()
    {
        var other = "pro_01hv8x4k2n3p5q6r7s8t9v0w9z";
        var snapshot = Map(Subscription(items: [Item(), Item(product: other, price: "pri_01hv8x4k2n3p5q6r7s8t9v0w9z", quantity: 3), Item()]));

        Assert.Equal([ProductId, other], snapshot.ProductIds);
        Assert.Equal(3, snapshot.LineItems.Count);
        Assert.Equal(3, snapshot.LineItems[1].Quantity);
        Assert.Null(snapshot.Price);
        Assert.Null(snapshot.Currency);
    }

    // Every payment currency of Paddle with its decimals, from "Supported currencies" in the Paddle docs (2026-12-24).
    private static readonly string[] ZeroDecimal = ["CLP", "JPY", "KRW", "VND"];

    private static readonly string[] TwoDecimal =
    [
        "ARS", "AUD", "BRL", "CAD", "CHF", "CNY", "COP", "CZK", "DKK", "EUR", "GBP", "HKD", "HUF", "ILS", "INR", "MXN", "NOK",
        "NZD", "PEN", "PLN", "RUB", "SEK", "SGD", "THB", "TRY", "TWD", "UAH", "USD", "ZAR",
    ];

    public static TheoryData<string, int> AllCurrencies()
    {
        var data = new TheoryData<string, int>();
        foreach (var code in ZeroDecimal)
        {
            data.Add(code, 0);
        }

        foreach (var code in TwoDecimal)
        {
            data.Add(code, 2);
        }

        return data;
    }

    [Fact]
    public void The_table_has_exactly_the_33_currencies_of_paddle()
    {
        Assert.Equal(33, ZeroDecimal.Length + TwoDecimal.Length);
        Assert.Equal(
            ZeroDecimal.Concat(TwoDecimal).Order(StringComparer.Ordinal),
            PaddleMapper.CurrencyDecimals.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(AllCurrencies))]
    public void Every_paddle_currency_reads_its_decimals(string currency, int places)
    {
        var snapshot = Map(Subscription(items: [Item(amount: "123456", currency: currency)]));

        Assert.Equal(places == 0 ? 123456m : 1234.56m, snapshot.Price);
        Assert.Equal(currency, snapshot.Currency);
    }

    [Theory]
    [InlineData("BHD")]
    [InlineData("XYZ")]
    [InlineData("us")]
    public void A_currency_that_paddle_does_not_list_gives_no_price(string currency)
    {
        var snapshot = Map(Subscription(items: [Item(currency: currency)]));

        Assert.Null(snapshot.Price);
        Assert.Null(snapshot.Currency);
    }

    [Fact]
    public void Chilean_peso_is_not_divided_by_100()
    {
        Assert.Equal(8000m, Map(Subscription(items: [Item(amount: "8000", currency: "CLP")])).Price);
    }

    [Theory]
    [InlineData("1999", "USD", 1, 19.99)]
    [InlineData("1999", "usd", 2, 39.98)]
    [InlineData("500", "JPY", 1, 500)]
    [InlineData("1000", "KRW", 3, 3000)]
    public void Price_is_the_list_price_of_one_item_in_major_units(string amount, string currency, int quantity, double expected)
    {
        var snapshot = Map(Subscription(items: [Item(quantity: quantity, amount: amount, currency: currency)]));

        Assert.Equal((decimal)expected, snapshot.Price);
        Assert.Equal(currency.ToUpperInvariant(), snapshot.Currency);
    }

    [Theory]
    [InlineData("12.5")]
    [InlineData("-5")]
    [InlineData("abc")]
    public void A_bad_amount_gives_no_price(string amount)
    {
        Assert.Null(Map(Subscription(items: [Item(amount: amount)])).Price);
    }

    [Fact]
    public void Items_without_a_product_are_skipped_and_quantity_defaults_to_one()
    {
        var snapshot = Map(Subscription(items: ["""{"status":"active","quantity":0,"price":{"id":"pri_01hv8x4k2n3p5q6r7s8t9v0w1x"}}""", Item(quantity: 0)]));

        var item = Assert.Single(snapshot.LineItems);
        Assert.Equal(1, item.Quantity);
    }

    [Theory]
    [InlineData("active")]
    [InlineData("trialing")]
    public void A_live_subscription_without_any_end_time_is_unknown_never_unlimited(string status)
    {
        var json = Subscription(status, period: false).Replace("\"next_billed_at\":null", "\"next_billed_at\":null", StringComparison.Ordinal);

        var snapshot = Map(json);

        Assert.Null(snapshot.ExpiresAt);
        Assert.Equal(SubscriptionStatus.Unknown, snapshot.Status);
        Assert.False(snapshot.GrantsAccess(Start));
    }

    [Fact]
    public void Past_due_without_an_end_time_stays_on_hold_and_grants_nothing()
    {
        var snapshot = Map(Subscription("past_due", period: false));

        Assert.Equal(SubscriptionStatus.OnHold, snapshot.Status);
        Assert.False(snapshot.GrantsAccess(Start));
    }

    [Fact]
    public void Subscription_without_an_id_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => PaddleMapper.ToSubscription(new PaddleSubscription(), StoreEnvironment.Sandbox, null));
        Assert.Throws<ArgumentNullException>(() => PaddleMapper.ToSubscription(null!, StoreEnvironment.Sandbox, null));
    }

    // Purchases

    private static PaddleTransaction Txn(string json) => JsonSerializer.Deserialize<PaddleTransaction>(json, Snake)!;

    [Theory]
    [InlineData("completed", PurchaseState.Purchased)]
    [InlineData("paid", PurchaseState.Pending)]
    [InlineData("billed", PurchaseState.Pending)]
    [InlineData("ready", PurchaseState.Pending)]
    [InlineData("draft", PurchaseState.Pending)]
    [InlineData("past_due", PurchaseState.Pending)]
    [InlineData("canceled", PurchaseState.Canceled)]
    [InlineData("something_new", PurchaseState.Unknown)]
    public void Purchase_state_table(string status, PurchaseState expected)
    {
        var snapshot = PaddleMapper.ToPurchase(Txn(Transaction(status)), StoreEnvironment.Sandbox, Token);

        Assert.Equal(expected, snapshot.State);
        Assert.Equal(expected == PurchaseState.Purchased, snapshot.GrantsAccess());
    }

    [Fact]
    public void Completed_purchase_with_a_full_refund_or_chargeback_is_refunded()
    {
        Assert.Equal(PurchaseState.Refunded, PaddleMapper.ToPurchase(Txn(Transaction()), StoreEnvironment.Sandbox, Token, PaddleMapper.EndKind.Refunded).State);
        Assert.Equal(PurchaseState.Refunded, PaddleMapper.ToPurchase(Txn(Transaction()), StoreEnvironment.Sandbox, Token, PaddleMapper.EndKind.ChargedBack).State);
    }

    [Fact]
    public void Purchase_fields()
    {
        var snapshot = PaddleMapper.ToPurchase(Txn(Transaction()), StoreEnvironment.Production, Token);

        Assert.Equal(Store.Paddle, snapshot.Store);
        Assert.Equal(StoreEnvironment.Production, snapshot.Environment);
        Assert.Equal(TransactionId, snapshot.TransactionId);
        Assert.Equal(Start.AddSeconds(5), snapshot.PurchasedAt);
        Assert.Equal(Token, snapshot.AccountToken);
        var item = Assert.Single(snapshot.LineItems);
        Assert.Equal(ProductId, item.ProductId);
        Assert.Equal(PriceId, item.PlanId);
        Assert.Null(PaddleMapper.ToPurchase(Txn(Transaction("paid")), StoreEnvironment.Sandbox, null).PurchasedAt);
        Assert.Throws<ArgumentException>(() => PaddleMapper.ToPurchase(new PaddleTransaction(), StoreEnvironment.Sandbox, null));
    }

    [Theory]
    [InlineData("""{"account_token":"abc"}""", "abc")]
    [InlineData("""{"account_token":"  "}""", null)]
    [InlineData("""{"account_token":5}""", null)]
    [InlineData("""{"other":"abc"}""", null)]
    public void Custom_data_value_reads_strings_only(string json, string? expected)
    {
        var data = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);

        Assert.Equal(expected, PaddleMapper.CustomDataValue(data, "account_token"));
        Assert.Null(PaddleMapper.CustomDataValue(null, "account_token"));
    }
}
