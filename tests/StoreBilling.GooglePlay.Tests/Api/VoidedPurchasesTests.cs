using System.Net;
using StoreBilling.GooglePlay.Tests.Fakes;

namespace StoreBilling.GooglePlay.Tests.Api;

public sealed class VoidedPurchasesTests
{
    private const string Page = """
        {
          "pageInfo": { "totalResults": 2, "resultPerPage": 2, "startIndex": 0 },
          "tokenPagination": { "nextPageToken": "page-token/2+=" },
          "voidedPurchases": [
            {
              "kind": "androidpublisher#voidedPurchase",
              "purchaseToken": "test-token-0001",
              "orderId": "GPA.0000-0000-0000-00001",
              "purchaseTimeMillis": "1772360430123",
              "voidedTimeMillis": "1772446830123",
              "voidedSource": 2,
              "voidedReason": 7,
              "someFutureField": true
            },
            {
              "kind": "androidpublisher#voidedPurchase",
              "purchaseToken": "test-token-0002",
              "orderId": "GPA.0000-0000-0000-00002..1",
              "purchaseTimeMillis": 1772360430000,
              "voidedTimeMillis": 1772446830000,
              "voidedSource": 0,
              "voidedReason": 99,
              "voidedQuantity": 1
            }
          ]
        }
        """;

    [Fact]
    public async Task Without_a_request_uses_the_google_defaults()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, Page);

        var page = await ApiHarness.Client(handler).ListVoidedPurchasesAsync();

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(ApiHarness.ApiRoot + "purchases/voidedpurchases", request.Uri.AbsoluteUri);
        Assert.Equal("Bearer " + FakeAccessTokenProvider.Token, request.Authorization);
        Assert.Equal(2, page.VoidedPurchases!.Count);
    }

    [Fact]
    public async Task Request_sets_every_query_parameter()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, Page);
        var request = new VoidedPurchasesRequest
        {
            StartTime = DateTimeOffset.FromUnixTimeMilliseconds(1772000000000),
            EndTime = DateTimeOffset.FromUnixTimeMilliseconds(1772500000000),
            IncludeSubscriptions = true,
            IncludeQuantityBasedPartialRefund = true,
            MaxResults = 50,
            PageToken = "page-token/2+=",
        };

        await ApiHarness.Client(handler).ListVoidedPurchasesAsync(request);

        Assert.Equal(
            "?startTime=1772000000000&endTime=1772500000000&type=1&includeQuantityBasedPartialRefund=true&maxResults=50&token=page-token%2F2%2B%3D",
            Assert.Single(handler.Requests).Uri.Query);
    }

    [Fact]
    public async Task Default_request_has_no_query()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{}");

        var page = await ApiHarness.Client(handler).ListVoidedPurchasesAsync(new VoidedPurchasesRequest());

        Assert.Equal("", Assert.Single(handler.Requests).Uri.Query);
        Assert.Null(page.VoidedPurchases);
        Assert.Null(page.TokenPagination);
    }

    [Fact]
    public async Task Result_is_typed()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, Page);

        var page = await ApiHarness.Client(handler).ListVoidedPurchasesAsync();

        Assert.Equal("page-token/2+=", page.TokenPagination!.NextPageToken);
        Assert.Equal(2, page.PageInfo!.TotalResults);
        var first = page.VoidedPurchases![0];
        Assert.Equal("test-token-0001", first.PurchaseToken);
        Assert.Equal("GPA.0000-0000-0000-00001", first.OrderId);
        Assert.Equal(1772360430123, first.PurchaseTimeMillis);
        Assert.Equal(1772446830123, first.VoidedTimeMillis);
        Assert.Equal(2, first.VoidedSource);
        Assert.Equal(7, first.VoidedReason);
        Assert.Null(first.VoidedQuantity);
        var second = page.VoidedPurchases[1];
        Assert.Equal(1772446830000, second.VoidedTimeMillis);
        Assert.Equal(99, second.VoidedReason);
        Assert.Equal(1, second.VoidedQuantity);
    }

    [Fact]
    public async Task To_string_hides_the_purchase_token()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, Page);

        var page = await ApiHarness.Client(handler).ListVoidedPurchasesAsync();
        var text = page.VoidedPurchases![0].ToString();

        Assert.DoesNotContain("test-token-0001", text, StringComparison.Ordinal);
        Assert.Contains("GPA.0000-0000-0000-00001", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Start_after_end_is_rejected_before_a_request()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, Page);
        var request = new VoidedPurchasesRequest { StartTime = ApiHarness.Now, EndTime = ApiHarness.Now.AddSeconds(-1) };

        await Assert.ThrowsAsync<ArgumentException>(() => ApiHarness.Client(handler).ListVoidedPurchasesAsync(request));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Max_results_must_be_positive(int maxResults)
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, Page);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ApiHarness.Client(handler).ListVoidedPurchasesAsync(new VoidedPurchasesRequest { MaxResults = maxResults }));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Page_token_longer_than_4_KiB_is_rejected()
    {
        var handler = FakeHttpMessageHandler.Json(HttpStatusCode.OK, Page);

        await Assert.ThrowsAsync<ArgumentException>(() => ApiHarness.Client(handler).ListVoidedPurchasesAsync(new VoidedPurchasesRequest { PageToken = new string('a', 4097) }));
    }

    [Fact]
    public async Task Errors_map_as_for_the_other_endpoints()
    {
        var handler = FakeHttpMessageHandler.Route(_ => FakeHttpMessageHandler.Error(HttpStatusCode.Forbidden, "permissionDenied"));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => ApiHarness.Client(handler).ListVoidedPurchasesAsync());

        Assert.False(e.IsTransient);
        Assert.Equal(403, e.StatusCode);
        Assert.Equal("permissionDenied", e.ErrorCode);
    }

    [Fact]
    public async Task Server_error_is_transient()
    {
        var handler = FakeHttpMessageHandler.Route(_ => FakeHttpMessageHandler.Error(HttpStatusCode.ServiceUnavailable));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => ApiHarness.Client(handler).ListVoidedPurchasesAsync());

        Assert.True(e.IsTransient);
    }

    [Fact]
    public async Task Paging_follows_the_next_page_token()
    {
        var handler = FakeHttpMessageHandler.Route(request => FakeHttpMessageHandler.Response(
            HttpStatusCode.OK,
            request.RequestUri!.Query.Contains("token=", StringComparison.Ordinal)
                ? """{"voidedPurchases":[{"orderId":"GPA.0000-0000-0000-00003"}]}"""
                : """{"voidedPurchases":[{"orderId":"GPA.0000-0000-0000-00001"}],"tokenPagination":{"nextPageToken":"next"}}"""));
        var client = ApiHarness.Client(handler);
        var orders = new List<string?>();

        string? pageToken = null;
        do
        {
            var page = await client.ListVoidedPurchasesAsync(new VoidedPurchasesRequest { PageToken = pageToken });
            orders.AddRange(page.VoidedPurchases?.Select(v => v.OrderId) ?? []);
            pageToken = page.TokenPagination?.NextPageToken;
        }
        while (pageToken is not null);

        Assert.Equal(["GPA.0000-0000-0000-00001", "GPA.0000-0000-0000-00003"], orders);
        Assert.Equal(2, handler.Requests.Count);
    }
}
