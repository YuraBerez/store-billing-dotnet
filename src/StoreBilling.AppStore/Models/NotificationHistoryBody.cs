namespace StoreBilling.AppStore.Models;

/// <summary>The JSON body of Get Notification History.</summary>
internal sealed record NotificationHistoryBody
{
    public long StartDate { get; init; }

    public long EndDate { get; init; }

    public string? NotificationType { get; init; }

    public string? NotificationSubtype { get; init; }

    public bool? OnlyFailures { get; init; }

    public string? TransactionId { get; init; }
}
