using System.Net;
using System.Text;

namespace StoreBilling.GooglePlay.Tests.Fakes;

/// <summary>
/// Serves JWKS documents by URL. Any other URL fails the test, so no request leaves the process.
/// </summary>
internal sealed class JwksHandler : HttpMessageHandler
{
    private readonly Dictionary<Uri, Func<CancellationToken, Task<HttpResponseMessage>>> routes = [];

    public List<Uri> Requests { get; } = [];

    public bool Disposed { get; private set; }

    public JwksHandler Serve(Uri url, string jwks) =>
        Route(url, _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(jwks, Encoding.UTF8, "application/json") }));

    public JwksHandler Route(Uri url, Func<CancellationToken, Task<HttpResponseMessage>> respond)
    {
        routes[url] = respond;
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        var uri = request.RequestUri!;
        Requests.Add(uri);
        if (!routes.TryGetValue(uri, out var respond))
        {
            throw new InvalidOperationException($"Unexpected request to {uri.Host}.");
        }

        return respond(cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }
}
