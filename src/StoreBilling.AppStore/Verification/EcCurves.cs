using System.Security.Cryptography;

namespace StoreBilling.AppStore.Verification;

/// <summary>Checks for the elliptic curve of a key.</summary>
internal static class EcCurves
{
    private const string P256Oid = "1.2.840.10045.3.1.7";

    /// <summary>Returns <see langword="true"/> when the key is on the NIST P-256 curve.</summary>
    public static bool IsP256(ECDsa key)
    {
        if (key.KeySize != 256)
        {
            return false;
        }

        var curve = key.ExportParameters(false).Curve;
        return curve.IsNamed
            && (curve.Oid.Value == P256Oid
                || curve.Oid.FriendlyName is "nistP256" or "ECDSA_P256" or "secp256r1" or "prime256v1");
    }
}
