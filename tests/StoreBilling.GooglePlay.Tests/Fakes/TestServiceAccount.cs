using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace StoreBilling.GooglePlay.Tests.Fakes;

/// <summary>A service account key made at test run time. Nothing here is a real key.</summary>
internal static class TestServiceAccount
{
    public const string Email = "play-api@example.iam.gserviceaccount.com";
    public static readonly Uri TokenUri = new("https://oauth.test/token");

    public static string Json(Uri? tokenUri = null)
    {
        using var rsa = RSA.Create(2048);
        return new JsonObject
        {
            ["type"] = "service_account",
            ["project_id"] = "example-project",
            ["private_key_id"] = "test-key-id-0001",
            ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(),
            ["client_email"] = Email,
            ["client_id"] = "100000000000000000002",
            ["token_uri"] = (tokenUri ?? TokenUri).AbsoluteUri,
        }.ToJsonString();
    }
}

/// <summary>Gives the same handler for every client name.</summary>
internal sealed class SingleHandlerFactory : IHttpMessageHandlerFactory
{
    private readonly HttpMessageHandler handler;

    public SingleHandlerFactory(HttpMessageHandler handler)
    {
        this.handler = handler;
    }

    public HttpMessageHandler CreateHandler(string name) => handler;
}
