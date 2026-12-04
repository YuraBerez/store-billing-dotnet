using System.Text;

namespace StoreBilling.AppStore;

/// <summary>
/// One page of Get Notification History, at most 20 records. The signed payloads are not
/// verified yet. <see cref="object.ToString"/> does not show them.
/// </summary>
public sealed record NotificationHistoryResponse
{
    /// <summary>The notification records on this page.</summary>
    public required IReadOnlyList<NotificationHistoryItem> NotificationHistory { get; init; }

    /// <summary><see langword="true"/> when more pages are available. Send <see cref="PaginationToken"/> to get the next page.</summary>
    public bool HasMore { get; init; }

    /// <summary>The token for the next page.</summary>
    public string? PaginationToken { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("HasMore = ").Append(HasMore)
            .Append(", NotificationHistory = ").Append(NotificationHistory.Count);
        return true;
    }
}
