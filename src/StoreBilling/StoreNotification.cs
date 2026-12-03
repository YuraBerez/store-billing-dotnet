namespace StoreBilling;

/// <summary>The store-neutral part of a notification from a store.</summary>
public abstract record StoreNotification
{
    /// <summary>The store that sent the notification.</summary>
    public required Store Store { get; init; }

    /// <summary>A unique identifier. Use it to deduplicate notifications.</summary>
    public required string NotificationId { get; init; }

    /// <summary>The store-neutral kind.</summary>
    public required NotificationKind Kind { get; init; }

    /// <summary>The notification type as the store sent it.</summary>
    public required string RawType { get; init; }

    /// <summary>The notification subtype as the store sent it, if any.</summary>
    public string? RawSubtype { get; init; }

    /// <summary>When the store sent the notification.</summary>
    public required DateTimeOffset SentAt { get; init; }

    /// <summary>The environment, or <see langword="null"/> when the payload has none.</summary>
    public StoreEnvironment? Environment { get; init; }
}
