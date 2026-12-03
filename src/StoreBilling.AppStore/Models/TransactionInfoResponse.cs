using System.Text;

namespace StoreBilling.AppStore;

/// <summary>
/// The response of Get Transaction Info. The signed transaction is not verified yet; verify it
/// with <see cref="SignedDataVerifier"/>. <see cref="object.ToString"/> does not show it.
/// </summary>
public sealed record TransactionInfoResponse
{
    /// <summary>The signed transaction (JWS).</summary>
    public required string SignedTransactionInfo { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("SignedTransactionInfo = ").Append(SignedTransactionInfo is null ? "null" : "***");
        return true;
    }
}
