using System.Text;

namespace StoreBilling.AppStore;

/// <summary>
/// The <c>data</c> block of an App Store Server Notification V2. The signed values are not
/// verified yet; verify them with <see cref="SignedDataVerifier"/>.
/// <see cref="object.ToString"/> does not show the signed values.
/// </summary>
public sealed record NotificationData
{
    /// <summary>The Apple ID of the app. Not present in Sandbox.</summary>
    public long? AppAppleId { get; init; }

    /// <summary>The bundle ID of the app.</summary>
    public string? BundleId { get; init; }

    /// <summary>The build version of the app.</summary>
    public string? BundleVersion { get; init; }

    /// <summary>The reason for a consumption request, if any.</summary>
    public string? ConsumptionRequestReason { get; init; }

    /// <summary>The server environment: <c>Production</c> or <c>Sandbox</c>.</summary>
    public string? Environment { get; init; }

    /// <summary>The signed transaction (JWS), if any.</summary>
    public string? SignedTransactionInfo { get; init; }

    /// <summary>The signed renewal info (JWS), if any.</summary>
    public string? SignedRenewalInfo { get; init; }

    /// <summary>The subscription status: 1 active, 2 expired, 3 billing retry, 4 grace period, 5 revoked.</summary>
    public int? Status { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("AppAppleId = ").Append(AppAppleId)
            .Append(", BundleId = ").Append(BundleId)
            .Append(", BundleVersion = ").Append(BundleVersion)
            .Append(", ConsumptionRequestReason = ").Append(ConsumptionRequestReason)
            .Append(", Environment = ").Append(Environment)
            .Append(", SignedTransactionInfo = ***")
            .Append(", SignedRenewalInfo = ***")
            .Append(", Status = ").Append(Status);
        return true;
    }
}
