namespace StoreBilling.AppStore;

/// <summary>Optional filters and paging for Get Transaction History.</summary>
public sealed record TransactionHistoryRequest
{
    /// <summary>The <see cref="HistoryResponse.Revision"/> of the previous page.</summary>
    public string? Revision { get; init; }

    /// <summary>Only transactions on or after this date.</summary>
    public DateTimeOffset? StartDate { get; init; }

    /// <summary>Only transactions before this date.</summary>
    public DateTimeOffset? EndDate { get; init; }

    /// <summary>Only transactions for these products.</summary>
    public IReadOnlyList<string>? ProductIds { get; init; }

    /// <summary>Only revoked (<see langword="true"/>) or only not revoked (<see langword="false"/>) transactions.</summary>
    public bool? Revoked { get; init; }

    /// <summary>The sort order: <c>ASCENDING</c> or <c>DESCENDING</c>.</summary>
    public string? Sort { get; init; }
}
