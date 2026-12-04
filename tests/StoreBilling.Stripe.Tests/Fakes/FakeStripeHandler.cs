using System.Net;
using System.Text;

namespace StoreBilling.Stripe.Tests.Fakes;

/// <summary>A request the fake handler received, with the headers that the tests check.</summary>
internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers)
{
    /// <summary>The path and the decoded query, for example <c>/v1/subscriptions/sub_1?expand[]=latest_invoice</c>.</summary>
    public string Target => Uri.AbsolutePath + Uri.UnescapeDataString(Uri.Query);
}

/// <summary>A fake Stripe API: routes requests by path to prepared responses and records them.</summary>
internal sealed class FakeStripeHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond;

    public FakeStripeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    {
        this.respond = respond;
    }

    public List<RecordedRequest> Requests { get; } = [];

    /// <summary>Called before the response, for example to move a fake clock during the call.</summary>
    public Action<HttpRequestMessage>? OnRequest { get; set; }

    /// <summary>Answers with the JSON of the first route whose key the request path starts with; 404 otherwise.</summary>
    public static FakeStripeHandler Routes(params (string PathPrefix, string Json)[] routes) =>
        new((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            foreach (var (prefix, json) in routes)
            {
                if (path.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return Task.FromResult(Json(HttpStatusCode.OK, json));
                }
            }

            return Task.FromResult(Error(HttpStatusCode.NotFound, "resource_missing"));
        });

    public static FakeStripeHandler Always(HttpResponseMessage response) => new((_, _) => Task.FromResult(response));

    public static FakeStripeHandler Throws(Exception exception) => new((_, _) => throw exception);

    public static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>A Stripe error body. The message repeats a request value, as Stripe messages can.</summary>
    public static HttpResponseMessage Error(HttpStatusCode status, string? code, string type = "invalid_request_error") =>
        Json(status, code is null
            ? $$"""{"error":{"type":"{{type}}","message":"No such object: 'sub_1QaBcD2eFgH3iJ4k'"} }"""
            : $$"""{"error":{"type":"{{type}}","code":"{{code}}","message":"No such object: 'sub_1QaBcD2eFgH3iJ4k'","param":"id"} }""");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(',', h.Value), StringComparer.OrdinalIgnoreCase);
        Requests.Add(new RecordedRequest(request.Method, request.RequestUri!, headers));
        OnRequest?.Invoke(request);
        return await respond(request, cancellationToken);
    }
}
