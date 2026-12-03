namespace StoreBilling;

/// <summary>The reason a verification failed.</summary>
public enum VerificationFailure
{
    /// <summary>Another reason.</summary>
    Unknown,

    /// <summary>The data is not well formed.</summary>
    MalformedData,

    /// <summary>The signature algorithm is not supported.</summary>
    UnsupportedAlgorithm,

    /// <summary>The certificate chain is not valid or not trusted.</summary>
    InvalidCertificateChain,

    /// <summary>The signature does not match the data.</summary>
    InvalidSignature,

    /// <summary>The data belongs to another app.</summary>
    AppIdentityMismatch,

    /// <summary>The data comes from an environment the host does not accept.</summary>
    EnvironmentNotAccepted,

    /// <summary>The product in the proof does not match the verified purchase.</summary>
    ProductMismatch,
}
