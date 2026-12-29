using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StoreBilling.AppStore.Tests.Fakes;
using StoreBilling.AppStore.Tests.TestPki;

namespace StoreBilling.AppStore.Tests.Notifications;

public sealed class AppStoreNotificationHistoryTests : IDisposable
{
    private readonly TestCertificateAuthority ca = TestCertificateAuthority.Create();
    private readonly TestApiKey key = new();

    public void Dispose()
    {
        ca.Dispose();
        key.Dispose();
    }

    [Fact]
    public async Task Page_has_verified_notifications_and_the_paging_data()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, Page(true, "next", SignedNotification("DID_RENEW"), SignedNotification("DID_FAIL_TO_RENEW")));

        var page = await History(handler).GetPageAsync(StoreEnvironment.Sandbox, Request());

        Assert.True(page.HasMore);
        Assert.Equal("next", page.PaginationToken);
        Assert.Collection(
            page.Items.Select(i => i.Notification),
            n =>
            {
                Assert.Equal("DID_RENEW", n.RawType);
                Assert.Equal(NotificationKind.SubscriptionRecovered, n.Kind);
                Assert.Equal(SubscriptionStatus.Active, n.Subscription!.Status);
            },
            n => Assert.Equal("DID_FAIL_TO_RENEW", n.RawType));
    }

    [Fact]
    public async Task Notification_that_fails_verification_is_a_failure_and_the_good_ones_stay()
    {
        var good = SignedNotification("DID_RENEW");
        var forged = SignedNotification("DID_RENEW") + "x";
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, Page(false, null, good, forged, "not-a-jws"));

        var page = await History(handler).GetPageAsync(StoreEnvironment.Sandbox, Request());

        var item = Assert.Single(page.Items);
        Assert.Equal(good, item.SignedPayload);
        Assert.Equal("DID_RENEW", item.Notification.RawType);
        Assert.Collection(
            page.Failures,
            f =>
            {
                Assert.Equal(1, f.Index);
                Assert.Equal(VerificationFailure.InvalidSignature, f.Reason);
            },
            f =>
            {
                Assert.Equal(2, f.Index);
                Assert.Equal(VerificationFailure.MalformedData, f.Reason);
            });
    }

    [Fact]
    public async Task Notification_with_a_malformed_base64url_part_is_a_failure_and_the_good_ones_stay()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, Page(false, null, SignedNotification("DID_RENEW"), "AAAAA.AAAA.AAAA"));

        var page = await History(handler).GetPageAsync(StoreEnvironment.Sandbox, Request());

        Assert.Single(page.Items);
        var failure = Assert.Single(page.Failures);
        Assert.Equal(1, failure.Index);
        Assert.Equal(VerificationFailure.MalformedData, failure.Reason);
    }

    [Fact]
    public async Task Failure_and_item_have_the_send_attempts_and_the_failure_has_no_payload()
    {
        var forged = SignedNotification("DID_RENEW") + "x";
        var attempts = new JsonArray(new JsonObject { ["attemptDate"] = 1000, ["sendAttemptResult"] = "TIMED_OUT" });
        var page = new JsonObject
        {
            ["notificationHistory"] = new JsonArray(
                new JsonObject { ["signedPayload"] = forged, ["sendAttempts"] = attempts.DeepClone() },
                new JsonObject { ["signedPayload"] = SignedNotification("SUBSCRIBED"), ["sendAttempts"] = attempts.DeepClone() }),
            ["hasMore"] = false,
        };

        var result = await History(FakeHttpMessageHandler.Json(HttpStatusCode.OK, page.ToJsonString()))
            .GetPageAsync(StoreEnvironment.Sandbox, Request());

        var failure = Assert.Single(result.Failures);
        Assert.Equal("TIMED_OUT", Assert.Single(failure.SendAttempts).SendAttemptResult);
        Assert.DoesNotContain(forged, failure.ToString(), StringComparison.Ordinal);
        Assert.Equal("TIMED_OUT", Assert.Single(Assert.Single(result.Items).SendAttempts).SendAttemptResult);
    }

    [Fact]
    public async Task GetAll_yields_notifications_and_failures_with_the_page_number()
    {
        var handler = new FakeHttpMessageHandler((request, _) => Task.FromResult(request.RequestUri!.Query switch
        {
            "" => FakeHttpMessageHandler.Response(HttpStatusCode.OK, Page(true, "t2", SignedNotification("DID_RENEW"))),
            _ => FakeHttpMessageHandler.Response(HttpStatusCode.OK, Page(false, null, "bad", SignedNotification("EXPIRED"))),
        }));

        var results = new List<AppStoreNotificationHistoryResult>();
        await foreach (var result in History(handler).GetAllAsync(StoreEnvironment.Sandbox, Request()))
        {
            results.Add(result);
        }

        Assert.Equal(["DID_RENEW", "EXPIRED"], results.Where(r => r.Item is not null).Select(r => r.Item!.Notification.RawType));
        var failure = Assert.Single(results, r => r.Failure is not null).Failure!;
        Assert.Equal(1, failure.PageNumber);
        Assert.Equal(0, failure.Index);
        Assert.All(results, r => Assert.True((r.Item is null) != (r.Failure is null)));
    }

    [Fact]
    public async Task Api_error_in_a_later_page_still_throws()
    {
        var handler = new FakeHttpMessageHandler((request, _) => Task.FromResult(request.RequestUri!.Query == ""
            ? FakeHttpMessageHandler.Response(HttpStatusCode.OK, Page(true, "t2", SignedNotification("DID_RENEW")))
            : FakeHttpMessageHandler.Error(HttpStatusCode.TooManyRequests, 4290000)));

        await Assert.ThrowsAsync<StoreApiException>(async () =>
        {
            await foreach (var unused in History(handler).GetAllAsync(StoreEnvironment.Sandbox, Request()))
            {
            }
        });
    }

    [Fact]
    public async Task Api_error_is_not_changed()
    {
        var handler = FakeHttpMessageHandler.Error(HttpStatusCode.TooManyRequests, 4290000);
        var history = History(new FakeHttpMessageHandler((_, _) => Task.FromResult(handler)));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => history.GetPageAsync(StoreEnvironment.Production, Request()));

        Assert.True(e.IsTransient);
    }

    [Fact]
    public async Task GetAll_follows_the_pagination_token_until_no_page_is_left()
    {
        var tokens = new List<string?>();
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            var token = request.RequestUri!.Query;
            tokens.Add(token);
            return Task.FromResult(token switch
            {
                "" => FakeHttpMessageHandler.Response(HttpStatusCode.OK, Page(true, "t2", SignedNotification("DID_RENEW"))),
                "?paginationToken=t2" => FakeHttpMessageHandler.Response(HttpStatusCode.OK, Page(true, "t3", SignedNotification("SUBSCRIBED"))),
                _ => FakeHttpMessageHandler.Response(HttpStatusCode.OK, Page(false, null, SignedNotification("EXPIRED"))),
            });
        });

        var types = new List<string?>();
        await foreach (var notification in History(handler).GetAllAsync(StoreEnvironment.Sandbox, Request()))
        {
            types.Add(notification.Item!.Notification.RawType);
        }

        Assert.Equal(["DID_RENEW", "SUBSCRIBED", "EXPIRED"], types);
        Assert.Equal(["", "?paginationToken=t2", "?paginationToken=t3"], tokens);
    }

    [Fact]
    public async Task GetAll_throws_when_more_pages_have_no_token()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, Page(true, null, SignedNotification("DID_RENEW")));

        var seen = 0;
        var e = await Assert.ThrowsAsync<StoreApiException>(async () =>
        {
            await foreach (var unused in History(handler).GetAllAsync(StoreEnvironment.Sandbox, Request()))
            {
                seen++;
            }
        });

        Assert.False(e.IsTransient);
        Assert.Equal(1, seen);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Arguments_are_checked()
    {
        var history = History(FakeHttpMessageHandler.Json(HttpStatusCode.OK, Page(false, null)));

        await Assert.ThrowsAsync<ArgumentNullException>(() => history.GetPageAsync(StoreEnvironment.Sandbox, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(async () =>
        {
            await foreach (var unused in history.GetAllAsync(StoreEnvironment.Sandbox, null!))
            {
            }
        });
        Assert.Throws<ArgumentNullException>(() => new AppStoreNotificationHistory(null!, Parser()));
        Assert.Throws<ArgumentNullException>(() => new AppStoreNotificationHistory(Client(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}")), null!));
    }

    private static NotificationHistoryRequest Request() => new()
    {
        StartDate = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero),
        EndDate = new DateTimeOffset(2025, 6, 2, 0, 0, 0, TimeSpan.Zero),
    };

    private static string Page(bool hasMore, string? token, params string[] signedPayloads)
    {
        var items = new JsonArray();
        foreach (var signedPayload in signedPayloads)
        {
            items.Add(new JsonObject { ["signedPayload"] = signedPayload });
        }

        var page = new JsonObject { ["notificationHistory"] = items, ["hasMore"] = hasMore, ["paginationToken"] = token };
        return page.ToJsonString();
    }

    private AppStoreNotificationHistory History(FakeHttpMessageHandler handler) => new(Client(handler), Parser());

    private AppStoreServerApiClient Client(FakeHttpMessageHandler handler) => ApiHarness.Client(handler, ApiHarness.Options(key));

    private AppStoreNotificationParser Parser() =>
        new(VerifierFactory.Create(ca), NullLogger<AppStoreNotificationParser>.Instance);

    private string SignedNotification(string type)
    {
        var payload = TestPayloads.Notification(notificationType: type);
        var data = payload["data"]!.AsObject();
        data["signedTransactionInfo"] = TestJws.Sign(TestPayloads.Transaction().ToJsonString(), ca);
        data["signedRenewalInfo"] = TestJws.Sign(TestPayloads.RenewalInfo().ToJsonString(), ca);
        return TestJws.Sign(payload.ToJsonString(), ca);
    }
}
