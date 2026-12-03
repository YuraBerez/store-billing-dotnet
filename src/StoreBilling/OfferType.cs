namespace StoreBilling;

/// <summary>The kind of offer applied to a subscription.</summary>
public enum OfferType
{
    /// <summary>No offer.</summary>
    None,

    /// <summary>An introductory offer.</summary>
    Introductory,

    /// <summary>A promotional offer.</summary>
    Promotional,

    /// <summary>An offer code.</summary>
    OfferCode,

    /// <summary>A win-back offer.</summary>
    WinBack,

    /// <summary>A retention offer.</summary>
    Retention,

    /// <summary>An offer type that this version does not know.</summary>
    Unknown,
}
