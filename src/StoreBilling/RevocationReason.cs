namespace StoreBilling;

/// <summary>Why a store revoked a purchase.</summary>
public enum RevocationReason
{
    /// <summary>The purchase is not revoked.</summary>
    None,

    /// <summary>The reason is not known.</summary>
    Unknown,

    /// <summary>Another reason, for example a billing problem.</summary>
    Other,

    /// <summary>A problem in the app caused the revocation.</summary>
    AppIssue,
}
