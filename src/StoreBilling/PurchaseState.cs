namespace StoreBilling;

/// <summary>Store-neutral state of a one-time purchase.</summary>
/// <remarks>New states can be added in minor versions; use a <c>default</c> branch when you switch on this enum.</remarks>
public enum PurchaseState
{
    /// <summary>The state could not be mapped.</summary>
    Unknown,

    /// <summary>The payment is not complete yet.</summary>
    Pending,

    /// <summary>Paid and valid.</summary>
    Purchased,

    /// <summary>Canceled or revoked by the store, for example when family sharing ends.</summary>
    Canceled,

    /// <summary>Refunded.</summary>
    Refunded,
}
