namespace StoreBilling.AppStore;

/// <summary>The response of Get All Subscription Statuses.</summary>
public sealed record StatusResponse
{
    /// <summary>One item for each subscription group.</summary>
    public required IReadOnlyList<SubscriptionGroupIdentifierItem> Data { get; init; }

    /// <summary>The server environment: <c>Production</c> or <c>Sandbox</c>.</summary>
    public string? Environment { get; init; }

    /// <summary>The Apple ID of the app. Not present in Sandbox.</summary>
    public long? AppAppleId { get; init; }

    /// <summary>The bundle ID of the app.</summary>
    public string? BundleId { get; init; }
}
