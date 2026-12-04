using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace StoreBilling.GooglePlay.Tests.TestOidc;

/// <summary>
/// An RSA 2048 key made at test run time, with its JWKS document. It signs synthetic OIDC tokens
/// as Pub/Sub does. Nothing here is a real key or a real token.
/// </summary>
internal sealed class TestOidcKey : IDisposable
{
    private readonly RSA rsa = RSA.Create(2048);

    public TestOidcKey(string keyId = "test-key-1")
    {
        KeyId = keyId;
    }

    public string KeyId { get; }

    public void Dispose() => rsa.Dispose();

    /// <summary>The JWKS document with this key and the extra keys.</summary>
    public string Jwks(params TestOidcKey[] extra)
    {
        var keys = new JsonArray();
        foreach (var key in new[] { this }.Concat(extra))
        {
            keys.Add(key.Jwk());
        }

        return new JsonObject { ["keys"] = keys }.ToJsonString();
    }

    public string Sign(JsonObject claims, string alg = "RS256", string? keyId = null)
    {
        var header = new JsonObject { ["alg"] = alg, ["kid"] = keyId ?? KeyId, ["typ"] = "JWT" };
        return Sign(header.ToJsonString(), claims.ToJsonString());
    }

    public string Sign(string headerJson, string claimsJson)
    {
        var signingInput = Base64Url(Encoding.UTF8.GetBytes(headerJson)) + "." + Base64Url(Encoding.UTF8.GetBytes(claimsJson));
        var signature = rsa.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return signingInput + "." + Base64Url(signature);
    }

    public static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private JsonObject Jwk()
    {
        var parameters = rsa.ExportParameters(includePrivateParameters: false);
        return new JsonObject
        {
            ["kty"] = "RSA",
            ["alg"] = "RS256",
            ["use"] = "sig",
            ["kid"] = KeyId,
            ["n"] = Base64Url(parameters.Modulus!),
            ["e"] = Base64Url(parameters.Exponent!),
        };
    }
}
