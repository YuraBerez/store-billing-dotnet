using Microsoft.Extensions.Logging;
using StoreBilling.AppStore.Logging;
using StoreBilling.AppStore.Verification;

namespace StoreBilling.AppStore;

/// <summary>
/// Verifies and parses App Store Server Notifications V2. Needs no API credentials. Thread safe;
/// register it as a singleton.
/// </summary>
/// <remarks>
/// The nested signed transaction must have the bundle ID and environment of the notification. The
/// nested renewal info must have the environment of the notification and the original
/// transaction ID of the transaction. A notification without a <c>data</c> block (for example a
/// <c>summary</c>) returns the kind and no snapshot.
/// </remarks>
public sealed class AppStoreNotificationParser : IAppStoreNotificationParser
{
    private readonly SignedDataVerifier verifier;
    private readonly ILogger logger;

    /// <summary>Creates the parser.</summary>
    /// <param name="verifier">The signed data verifier.</param>
    /// <param name="logger">The logger.</param>
    public AppStoreNotificationParser(SignedDataVerifier verifier, ILogger<AppStoreNotificationParser> logger)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(logger);

        this.verifier = verifier;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task<AppStoreNotification> ParseAsync(string signedPayload, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(signedPayload);
        var payload = await verifier.VerifyNotificationAsync(signedPayload, ct).ConfigureAwait(false);
        var identity = NotificationIdentity.From(payload);
        var environment = AppStoreMapper.ToEnvironment(identity.Environment);

        JwsTransaction? transaction = null;
        JwsRenewalInfo? renewal = null;
        if (payload.Data is { } data)
        {
            if (data.SignedTransactionInfo is { } signedTransaction)
            {
                transaction = await verifier.VerifyTransactionAsync(signedTransaction, ct).ConfigureAwait(false);
                if (!string.Equals(transaction.BundleId, identity.BundleId, StringComparison.Ordinal)
                    || !string.Equals(transaction.Environment, identity.Environment, StringComparison.Ordinal))
                {
                    throw Mismatch("The signed transaction does not match the app or environment of the notification.");
                }
            }

            if (data.SignedRenewalInfo is { } signedRenewal)
            {
                renewal = await verifier.VerifyRenewalInfoAsync(signedRenewal, ct).ConfigureAwait(false);
                if (!string.Equals(renewal.Environment, identity.Environment, StringComparison.Ordinal)
                    || (transaction is not null
                        && !string.Equals(renewal.OriginalTransactionId, transaction.OriginalTransactionId, StringComparison.Ordinal)))
                {
                    throw Mismatch("The signed renewal info does not match the transaction or environment of the notification.");
                }
            }
        }

        AppStoreLog.NotificationParsed(logger, payload.NotificationType, payload.Subtype, environment);
        var isSubscription = transaction is not null && AppStoreMapper.IsAutoRenewable(transaction);
        var signedAt = DateTimeOffset.FromUnixTimeMilliseconds(payload.SignedDate);
        return new AppStoreNotification
        {
            Store = Store.AppStore,
            NotificationId = payload.NotificationUuid,
            Kind = AppStoreMapper.ToNotificationKind(payload.NotificationType, payload.Subtype),
            RawType = payload.NotificationType,
            RawSubtype = payload.Subtype,
            SentAt = signedAt,
            Environment = environment,
            Payload = payload,
            Transaction = transaction,
            RenewalInfo = renewal,
            Subscription = isSubscription && transaction is not null
                ? AppStoreMapper.ToSubscriptionSnapshot(transaction, renewal, payload.Data?.Status) with { ObservedAt = signedAt }
                : null,
            Purchase = !isSubscription && transaction is not null
                ? AppStoreMapper.ToPurchaseSnapshot(transaction) with { ObservedAt = signedAt }
                : null,
        };
    }

    private static SignatureVerificationException Mismatch(string message) =>
        new(VerificationFailure.AppIdentityMismatch, message);
}
