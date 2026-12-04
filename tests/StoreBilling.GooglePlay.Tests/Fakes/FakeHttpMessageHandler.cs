using System.Net;
using System.Text;

namespace StoreBilling.GooglePlay.Tests.Fakes;

/// <summary>A request the fake handler received.</summary>
internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, string? Authorization, string? Body = null, string? ContentType = null);

/// <summary>An <see cref="HttpMessageHandler"/> that returns prepared responses and records the requests.</summary>
internal sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond;

    public FakeHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    {
        this.respond = respond;
    }

    public List<RecordedRequest> Requests { get; } = [];

    /// <summary>Returns the same status and JSON body for every request.</summary>
    public static FakeHttpMessageHandler Json(HttpStatusCode status, string body) =>
        new((_, _) => Task.FromResult(Response(status, body)));

    /// <summary>Picks the response by the request.</summary>
    public static FakeHttpMessageHandler Route(Func<HttpRequestMessage, HttpResponseMessage> route) =>
        new((request, _) => Task.FromResult(route(request)));

    public static HttpResponseMessage Response(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>A Google API error body.</summary>
    public static HttpResponseMessage Error(HttpStatusCode status, string? reason = "synthetic", string googleStatus = "FAILED_PRECONDITION") =>
        Response(status, reason is null
            ? $$$"""{"error":{"code":{{{(int)status}}},"message":"Synthetic error.","status":"{{{googleStatus}}}"}}"""
            : $$$"""{"error":{"code":{{{(int)status}}},"message":"Synthetic error.","status":"{{{googleStatus}}}","errors":[{"domain":"androidpublisher","reason":"{{{reason}}}","message":"Synthetic error."}]}}""");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new RecordedRequest(
            request.Method,
            request.RequestUri!,
            request.Headers.Authorization?.ToString(),
            body,
            request.Content?.Headers.ContentType?.MediaType));
        return await respond(request, cancellationToken);
    }
}
