using System.Security.Cryptography;

namespace StoreBilling.AppStore.Tests.TestPki;

/// <summary>A generated App Store Server API key. Nothing is written to disk.</summary>
internal sealed class TestApiKey : IDisposable
{
    public const string IssuerId = "11111111-2222-3333-4444-555555555555";
    public const string KeyId = "ABCDEFGHIJ";

    public TestApiKey(ECCurve? curve = null)
    {
        Key = ECDsa.Create(curve ?? ECCurve.NamedCurves.nistP256);
        Pem = Key.ExportPkcs8PrivateKeyPem();
    }

    public ECDsa Key { get; }

    public string Pem { get; }

    public void Apply(AppStoreOptions options)
    {
        options.IssuerId = IssuerId;
        options.KeyId = KeyId;
        options.PrivateKeyPem = Pem;
    }

    public void Dispose() => Key.Dispose();
}
