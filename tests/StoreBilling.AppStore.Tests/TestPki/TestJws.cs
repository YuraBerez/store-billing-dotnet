using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace StoreBilling.AppStore.Tests.TestPki;

/// <summary>Builds synthetic compact JWS values signed by the test certificate authority.</summary>
internal static class TestJws
{
    public static string Sign(string payloadJson, TestCertificateAuthority ca, string alg = "ES256") =>
        Sign(payloadJson, ca.X5c, ca.SigningKey, alg);

    public static string Sign(string payloadJson, IEnumerable<byte[]> x5c, ECDsa key, string alg = "ES256")
    {
        var header = new JsonObject
        {
            ["alg"] = alg,
            ["x5c"] = new JsonArray(x5c.Select(c => (JsonNode)JsonValue.Create(Convert.ToBase64String(c))).ToArray()),
        };
        return SignRaw(header.ToJsonString(), payloadJson, key);
    }

    public static string SignRaw(string headerJson, string payloadJson, ECDsa key)
    {
        var signingInput = Base64Url(Encoding.UTF8.GetBytes(headerJson)) + "." + Base64Url(Encoding.UTF8.GetBytes(payloadJson));
        var signature = key.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256);
        return signingInput + "." + Base64Url(signature);
    }

    /// <summary>Same as <see cref="Sign(string, TestCertificateAuthority, string)"/>, but with a DER-encoded signature.</summary>
    public static string SignDer(string payloadJson, TestCertificateAuthority ca)
    {
        var parts = Sign(payloadJson, ca).Split('.');
        var signingInput = parts[0] + "." + parts[1];
        var der = ca.SigningKey.SignData(
            Encoding.ASCII.GetBytes(signingInput),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence);
        return signingInput + "." + Base64Url(der);
    }

    /// <summary>Replaces the payload part and keeps the original header and signature.</summary>
    public static string ReplacePayload(string jws, string payloadJson)
    {
        var parts = jws.Split('.');
        return parts[0] + "." + Base64Url(Encoding.UTF8.GetBytes(payloadJson)) + "." + parts[2];
    }

    public static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
