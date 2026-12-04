using System.Text;

namespace StoreBilling;

/// <summary>A store-neutral view of one one-time purchase.</summary>
public sealed record PurchaseSnapshot
{
    /// <summary>The store that sold the purchase.</summary>
    public required Store Store { get; init; }

    /// <summary>The environment the purchase comes from.</summary>
    public required StoreEnvironment Environment { get; init; }

    /// <summary>The store transaction identifier, if known.</summary>
    public string? TransactionId { get; init; }

    /// <summary>The purchase token, if the store has one. <see cref="object.ToString"/> does not show it.</summary>
    public string? PurchaseToken { get; init; }

    /// <summary>The products in the purchase.</summary>
    public required IReadOnlyList<LineItem> LineItems { get; init; }

    /// <summary>The purchase state.</summary>
    public required PurchaseState State { get; init; }

    /// <summary>When the purchase was made, if known.</summary>
    public DateTimeOffset? PurchasedAt { get; init; }

    /// <summary>The account identifier the app attached to the purchase, if any.</summary>
    public string? AccountToken { get; init; }

    /// <summary>How the account owns the purchase.</summary>
    public Ownership Ownership { get; init; }

    /// <summary>Whether the purchase is acknowledged. Always <see langword="true"/> for the App Store.</summary>
    public bool IsAcknowledged { get; init; } = true;

    /// <summary>
    /// When the store state was observed: the clock time just before the store API call that
    /// returned the state (a lower bound of the time the store built it), or the signed date of the
    /// notification for a snapshot taken from a signed App Store notification. <see langword="null"/> for a snapshot that the host builds itself. It is part of
    /// record equality.
    /// </summary>
    public DateTimeOffset? ObservedAt { get; init; }

    /// <summary>Returns <see langword="true"/> when the purchase grants access.</summary>
    public bool GrantsAccess() => State == PurchaseState.Purchased;

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Store = ").Append(Store)
            .Append(", Environment = ").Append(Environment)
            .Append(", TransactionId = ").Append(TransactionId)
            .Append(", PurchaseToken = ").Append(PurchaseToken is null ? "null" : "***")
            .Append(", LineItems = ").Append(LineItems.Count)
            .Append(", State = ").Append(State);
        return true;
    }
}
