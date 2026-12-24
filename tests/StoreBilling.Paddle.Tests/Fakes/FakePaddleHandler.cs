using System.Net;
using System.Text;

namespace StoreBilling.Paddle.Tests.Fakes;

/// <summary>A request the fake handler received, with the headers that the tests check.</summary>
internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers)
{
    /// <summary>The path and the decoded query, for example <c>/subscriptions/sub_1</c>.</summary>
    public string Target => Uri.AbsolutePath + Uri.UnescapeDataString(Uri.Query);
}

/// <summary>A fake Paddle API: routes requests by path to prepared responses and records them.</summary>
internal sealed class FakePaddleHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond;

    public FakePaddleHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    {
        this.respond = respond;
    }

    public List<RecordedRequest> Requests { get; } = [];

    /// <summary>Called before the response, for example to move a fake clock during the call.</summary>
    public Action<HttpRequestMessage>? OnRequest { get; set; }

    /// <summary>Answers with the JSON of the first route whose key matches the path and query start; 404 otherwise.</summary>
    public static FakePaddleHandler Routes(params (string Prefix, string Json)[] routes) =>
        new((request, _) =>
        {
            var target = request.RequestUri!.AbsolutePath + Uri.UnescapeDataString(request.RequestUri.Query);
            foreach (var (prefix, json) in routes)
            {
                if (target.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return Task.FromResult(Json(HttpStatusCode.OK, json));
                }
            }

            return Task.FromResult(Error(HttpStatusCode.NotFound, "not_found"));
        });

    public static FakePaddleHandler Always(HttpResponseMessage response) => new((_, _) => Task.FromResult(response));

    public static FakePaddleHandler Throws(Exception exception) => new((_, _) => throw exception);

    public static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>A Paddle error body. The detail repeats a request value, as Paddle details can.</summary>
    public static HttpResponseMessage Error(HttpStatusCode status, string? code, string type = "request_error") =>
        Json(status, code is null
            ? $$$"""{"error":{"type":"{{{type}}}","detail":"Entity sub_01hv8x4k2n3p5q6r7s8t9v0w1x not found"},"meta":{"request_id":"req-0001"}}"""
            : $$$"""{"error":{"type":"{{{type}}}","code":"{{{code}}}","detail":"Entity sub_01hv8x4k2n3p5q6r7s8t9v0w1x not found"},"meta":{"request_id":"req-0001"}}""");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(',', h.Value), StringComparer.OrdinalIgnoreCase);
        Requests.Add(new RecordedRequest(request.Method, request.RequestUri!, headers));
        OnRequest?.Invoke(request);
        return await respond(request, cancellationToken);
    }
}
