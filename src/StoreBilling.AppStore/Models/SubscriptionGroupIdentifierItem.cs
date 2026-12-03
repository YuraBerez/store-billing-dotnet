namespace StoreBilling.AppStore;

/// <summary>The statuses of the subscriptions in one subscription group.</summary>
public sealed record SubscriptionGroupIdentifierItem
{
    /// <summary>The subscription group identifier.</summary>
    public string? SubscriptionGroupIdentifier { get; init; }

    /// <summary>The latest transaction of each subscription in the group.</summary>
    public required IReadOnlyList<LastTransactionsItem> LastTransactions { get; init; }
}
