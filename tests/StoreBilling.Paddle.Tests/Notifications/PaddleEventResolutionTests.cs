using System.Net;
using StoreBilling.Paddle.Tests.Fakes;
using static StoreBilling.Paddle.Tests.Fakes.PaddleApi;

namespace StoreBilling.Paddle.Tests.Notifications;

public sealed class PaddleEventResolutionTests
{
    private const string EventId = "evt_01m907y5800000000000000000"; // a ULID: 2026-12-04T10:00:00Z

    private readonly PaddleWebhook hook = new();

    private static FakePaddleHandler Handler(string type, string data, string? subscription = null, string? transaction = null, string? adjustments = null) =>
        FakePaddleHandler.Routes(
            ("/events", List(false, Event(EventId, type, data))),
            ($"/subscriptions/{SubscriptionId}", Data(subscription ?? Subscription())),
            ($"/transactions/{TransactionId}", Data(transaction ?? Transaction())),
            ("/transactions?", List(false, Transaction())),
            ("/adjustments", adjustments ?? List(false)));

    [Theory]
    [InlineData("subscription.activated")]
    [InlineData("subscription.updated")]
    [InlineData("subscription.past_due")]
    public async Task Subscription_events_resolve_the_current_subscription(string type)
    {
        var handler = Handler(type, $$"""{"id":"{{SubscriptionId}}","status":"active"}""");

        var notification = (await hook.Parser(handler).GetEventAsync(EventId))!;

        Assert.Equal(SubscriptionId, notification.Subscription!.SubscriptionId);
        Assert.Null(notification.Purchase);
        Assert.Equal(EventId, notification.NotificationId);
        Assert.Equal(type, notification.RawType);
        Assert.Equal(SubscriptionStatus.Active, notification.Subscription.Status);
    }

    [Fact]
    public async Task The_state_is_the_current_state_not_the_state_in_the_event()
    {
        // The event says active; the API says past due now.
        var handler = Handler("subscription.activated", $$"""{"id":"{{SubscriptionId}}","status":"active"}""", subscription: Subscription("past_due"));

        var notification = (await hook.Parser(handler).GetEventAsync(EventId))!;

        Assert.Equal(SubscriptionStatus.OnHold, notification.Subscription!.Status);
    }

    [Fact]
    public async Task Transaction_of_a_subscription_resolves_the_subscription()
    {
        var handler = Handler("transaction.completed", $$"""{"id":"{{TransactionId}}","origin":"subscription_recurring","subscription_id":"{{SubscriptionId}}"}""");

        var notification = (await hook.Parser(handler).GetEventAsync(EventId))!;

        Assert.Equal(NotificationKind.SubscriptionRenewed, notification.Kind);
        Assert.NotNull(notification.Subscription);
        Assert.Null(notification.Purchase);
    }

    [Fact]
    public async Task One_time_transaction_resolves_the_purchase()
    {
        var handler = Handler("transaction.completed", $$"""{"id":"{{TransactionId}}","origin":"web","subscription_id":null}""");

        var notification = (await hook.Parser(handler).GetEventAsync(EventId))!;

        Assert.Equal(NotificationKind.PurchaseCompleted, notification.Kind);
        Assert.Equal(TransactionId, notification.Purchase!.TransactionId);
        Assert.Null(notification.Subscription);
    }

    [Fact]
    public async Task Adjustment_resolves_the_subscription_or_the_purchase()
    {
        var withSubscription = Handler("adjustment.created", $$"""{"id":"{{AdjustmentId}}","action":"refund","status":"approved","type":"full","transaction_id":"{{TransactionId}}","subscription_id":"{{SubscriptionId}}"}""");
        var oneTime = Handler("adjustment.updated", $$"""{"id":"{{AdjustmentId}}","action":"refund","status":"approved","type":"full","transaction_id":"{{TransactionId}}","subscription_id":null}""",
            adjustments: List(false, Adjustment()));

        var first = (await hook.Parser(withSubscription).GetEventAsync(EventId))!;
        var second = (await hook.Parser(oneTime).GetEventAsync(EventId))!;

        Assert.NotNull(first.Subscription);
        Assert.Equal(NotificationKind.Refunded, first.Kind);
        Assert.Equal(PurchaseState.Refunded, second.Purchase!.State);
        Assert.Null(second.Subscription);
    }

    [Fact]
    public async Task Other_entities_resolve_no_state_and_make_no_state_call()
    {
        var handler = Handler("customer.updated", """{"id":"ctm_01hv8x4k2n3p5q6r7s8t9v0w1x"}""");

        var notification = (await hook.Parser(handler).GetEventAsync(EventId))!;

        Assert.Null(notification.Subscription);
        Assert.Null(notification.Purchase);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Entity_that_is_gone_gives_no_state_and_a_warning()
    {
        var handler = FakePaddleHandler.Routes(
            ("/events", List(false, Event(EventId, "subscription.updated", $$"""{"id":"{{SubscriptionId}}"}"""))));

        var notification = (await hook.Parser(handler).GetEventAsync(EventId))!;

        Assert.Null(notification.Subscription);
        var entry = Assert.Single(hook.ParserLog.Entries, e => e.EventId.Id == 4002);
        Assert.DoesNotContain(SubscriptionId, entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_event_is_null_not_an_exception_and_logs_no_id()
    {
        var handler = FakePaddleHandler.Routes(("/events", List(false)));

        var notification = await hook.Parser(handler).GetEventAsync(EventId);

        Assert.Null(notification);
        var entry = Assert.Single(hook.ParserLog.Entries, e => e.EventId.Id == 4002);
        Assert.DoesNotContain(EventId, entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_transaction_of_a_subscription_in_an_adjustment_without_one_gives_no_state_not_a_crash()
    {
        // The adjustment has no subscription_id, but its transaction belongs to a subscription: the purchase read is malformed data.
        var handler = Handler(
            "adjustment.created",
            $$"""{"id":"{{AdjustmentId}}","action":"refund","status":"approved","type":"full","transaction_id":"{{TransactionId}}","subscription_id":null}""",
            transaction: Transaction(subscriptionId: SubscriptionId));

        var notification = await hook.Parser(handler).GetEventAsync(EventId);

        Assert.NotNull(notification);
        Assert.Null(notification.Purchase);
        Assert.Null(notification.Subscription);
        Assert.Single(hook.ParserLog.Entries, e => e.EventId.Id == 4002);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.BadGateway, true)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    public async Task Transient_and_key_errors_are_not_swallowed(HttpStatusCode status, bool transient)
    {
        var handler = new FakePaddleHandler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.StartsWith("/events", StringComparison.Ordinal)
            ? FakePaddleHandler.Json(HttpStatusCode.OK, List(false, Event(EventId, "subscription.updated", $$"""{"id":"{{SubscriptionId}}"}""")))
            : FakePaddleHandler.Error(status, "x")));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => hook.Parser(handler).GetEventAsync(EventId));

        Assert.Equal(transient, e.IsTransient);
    }

    [Fact]
    public async Task List_events_pages_by_the_last_event_id_and_resolves_no_state()
    {
        var first = "evt_01hv8x4k2n3p5q6r7s8t9v0w1a";
        var second = "evt_01hv8x4k2n3p5q6r7s8t9v0w1b";
        var handler = new FakePaddleHandler((request, _) =>
        {
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            var json = query.Contains("after=" + first, StringComparison.Ordinal)
                ? List(false, Event(second, "subscription.canceled", $$"""{"id":"{{SubscriptionId}}"}"""))
                : List(true, Event(first, "subscription.activated", $$"""{"id":"{{SubscriptionId}}"}"""));
            return Task.FromResult(FakePaddleHandler.Json(HttpStatusCode.OK, json));
        });

        var notifications = new List<PaddleNotification>();
        await foreach (var notification in hook.Parser(handler).ListEventsAsync(Start, ["subscription.activated", "subscription.canceled"]))
        {
            notifications.Add(notification);
        }

        Assert.Equal([first, second], notifications.Select(n => n.NotificationId));
        Assert.Equal([NotificationKind.SubscriptionPurchased, NotificationKind.SubscriptionExpired], notifications.Select(n => n.Kind));
        Assert.All(notifications, n => Assert.Null(n.Subscription));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("event_type=subscription.activated,subscription.canceled", handler.Requests[0].Target, StringComparison.Ordinal);
    }

    [Fact]
    public async Task List_events_stops_on_an_empty_page_even_if_more_is_claimed()
    {
        var handler = FakePaddleHandler.Routes(("/events", List(true)));

        var notifications = new List<PaddleNotification>();
        await foreach (var notification in hook.Parser(handler).ListEventsAsync(Start))
        {
            notifications.Add(notification);
        }

        Assert.Empty(notifications);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Constructor_arguments_are_checked()
    {
        var options = Microsoft.Extensions.Options.Options.Create(hook.Options);
        var client = Client(FakePaddleHandler.Routes());
        var verifier = new PaddleVerifier(client, options, new ListLogger<PaddleVerifier>());

        Assert.Throws<ArgumentNullException>(() => new PaddleNotificationParser(null!, client, verifier, options, hook.ParserLog));
        Assert.Throws<ArgumentNullException>(() => new PaddleNotificationParser(hook.Verifier(), null!, verifier, options, hook.ParserLog));
        Assert.Throws<ArgumentNullException>(() => new PaddleNotificationParser(hook.Verifier(), client, null!, options, hook.ParserLog));
        hook.Options.Environment = null;
        Assert.Throws<StoreConfigurationException>(() => new PaddleNotificationParser(hook.Verifier(), client, new PaddleVerifier(client, options, new ListLogger<PaddleVerifier>()), options, hook.ParserLog));
        await Task.CompletedTask;
    }
}
