using System.Text;

namespace StoreBilling.AppStore;

/// <summary>
/// One page of Get Transaction History. The signed transactions are not verified yet; verify them
/// with <see cref="SignedDataVerifier"/>. <see cref="object.ToString"/> does not show them.
/// </summary>
public sealed record HistoryResponse
{
    /// <summary>The Apple ID of the app. Not present in Sandbox.</summary>
    public long? AppAppleId { get; init; }

    /// <summary>The bundle ID of the app.</summary>
    public string? BundleId { get; init; }

    /// <summary>The server environment: <c>Production</c> or <c>Sandbox</c>.</summary>
    public string? Environment { get; init; }

    /// <summary><see langword="true"/> when more pages are available. Send <see cref="Revision"/> to get the next page.</summary>
    public bool HasMore { get; init; }

    /// <summary>The token for the next page.</summary>
    public string? Revision { get; init; }

    /// <summary>The signed transactions (JWS) on this page, at most 20.</summary>
    public required IReadOnlyList<string> SignedTransactions { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("AppAppleId = ").Append(AppAppleId)
            .Append(", BundleId = ").Append(BundleId)
            .Append(", Environment = ").Append(Environment)
            .Append(", HasMore = ").Append(HasMore)
            .Append(", SignedTransactions = ").Append(SignedTransactions.Count);
        return true;
    }
}
