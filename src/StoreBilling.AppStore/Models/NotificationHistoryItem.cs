using System.Text;

namespace StoreBilling.AppStore;

/// <summary>One notification that Apple tried to send to your server.</summary>
public sealed record NotificationHistoryItem
{
    /// <summary>The signed payload (JWS) of the notification, as your server got it or would get it.</summary>
    public required string SignedPayload { get; init; }

    /// <summary>The attempts to send the notification, at most six. Can be empty or missing.</summary>
    public IReadOnlyList<NotificationSendAttempt>? SendAttempts { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("SendAttempts = ").Append(SendAttempts?.Count ?? 0);
        return true;
    }
}
