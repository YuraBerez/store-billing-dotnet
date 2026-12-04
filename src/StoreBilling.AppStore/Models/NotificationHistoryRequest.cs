namespace StoreBilling.AppStore;

/// <summary>
/// The time span, filters and paging of Get Notification History. Apple keeps the history for
/// 180 days in Production and 30 days in Sandbox.
/// </summary>
/// <remarks>
/// Apple does not accept <see cref="NotificationType"/> and <see cref="TransactionId"/> together.
/// A <see cref="NotificationSubtype"/> needs a <see cref="NotificationType"/>.
/// </remarks>
public sealed record NotificationHistoryRequest
{
    /// <summary>The start of the time span. It must be before <see cref="EndDate"/>.</summary>
    public required DateTimeOffset StartDate { get; init; }

    /// <summary>The end of the time span. A date in the future means now.</summary>
    public required DateTimeOffset EndDate { get; init; }

    /// <summary>Only notifications of this type, for example <c>DID_RENEW</c>.</summary>
    public string? NotificationType { get; init; }

    /// <summary>Only notifications of this subtype. Needs <see cref="NotificationType"/>.</summary>
    public string? NotificationSubtype { get; init; }

    /// <summary>
    /// <see langword="true"/> returns only the notifications that did not reach your server, and
    /// the ones that Apple still retries.
    /// </summary>
    public bool? OnlyFailures { get; init; }

    /// <summary>Only notifications of the customer of this transaction (any transaction ID, also an original one).</summary>
    public string? TransactionId { get; init; }

    /// <summary>The <see cref="NotificationHistoryResponse.PaginationToken"/> of the previous page. Leave it empty for the first page.</summary>
    public string? PaginationToken { get; init; }
}
