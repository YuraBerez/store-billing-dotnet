namespace StoreBilling;

/// <summary>How the account owns a purchase.</summary>
public enum Ownership
{
    /// <summary>Not known.</summary>
    Unknown,

    /// <summary>The account bought it.</summary>
    Purchased,

    /// <summary>A family member shares it.</summary>
    FamilyShared,

    /// <summary>An organization assigned it to the account.</summary>
    Assigned,
}
