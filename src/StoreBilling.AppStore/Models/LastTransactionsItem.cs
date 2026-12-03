using System.Text;

namespace StoreBilling.AppStore;

/// <summary>
/// The status and latest signed data of one subscription. The signed values are not verified yet;
/// verify them with <see cref="SignedDataVerifier"/>. <see cref="object.ToString"/> does not show them.
/// </summary>
public sealed record LastTransactionsItem
{
    /// <summary>The subscription status: 1 active, 2 expired, 3 billing retry, 4 grace period, 5 revoked.</summary>
    public int? Status { get; init; }

    /// <summary>The original transaction ID of the subscription.</summary>
    public string? OriginalTransactionId { get; init; }

    /// <summary>The latest signed transaction (JWS).</summary>
    public string? SignedTransactionInfo { get; init; }

    /// <summary>The latest signed renewal info (JWS).</summary>
    public string? SignedRenewalInfo { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Status = ").Append(Status)
            .Append(", OriginalTransactionId = ").Append(OriginalTransactionId)
            .Append(", SignedTransactionInfo = ***")
            .Append(", SignedRenewalInfo = ***");
        return true;
    }
}
