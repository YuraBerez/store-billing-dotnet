namespace StoreBilling.AppStore;

/// <summary>The response of Request a Test Notification.</summary>
public sealed record SendTestNotificationResponse
{
    /// <summary>The token that identifies the test notification.</summary>
    public required string TestNotificationToken { get; init; }
}
