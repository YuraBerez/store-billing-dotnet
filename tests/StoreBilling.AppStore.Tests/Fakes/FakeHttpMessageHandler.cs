using System.Net;
using System.Text;

namespace StoreBilling.AppStore.Tests.Fakes;

/// <summary>A request the fake handler received.</summary>
internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, string? Authorization);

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

    /// <summary>Picks the response by the request path.</summary>
    public static FakeHttpMessageHandler Route(Func<Uri, HttpResponseMessage> route) =>
        new((request, _) => Task.FromResult(route(request.RequestUri!)));

    public static HttpResponseMessage Response(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Error(HttpStatusCode status, long errorCode) =>
        Response(status, $$"""{"errorCode":{{errorCode}},"errorMessage":"Synthetic error."}""");

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(new RecordedRequest(request.Method, request.RequestUri!, request.Headers.Authorization?.ToString()));
        return respond(request, cancellationToken);
    }
}
