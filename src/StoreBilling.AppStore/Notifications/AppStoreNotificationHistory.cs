using System.Runtime.CompilerServices;
using System.Text;

namespace StoreBilling.AppStore;

/// <summary>One verified notification of the history, with the payload it came from.</summary>
public sealed record AppStoreNotificationHistoryItem
{
    /// <summary>The verified and parsed notification.</summary>
    public required AppStoreNotification Notification { get; init; }

    /// <summary>
    /// The raw signed payload (JWS) as Apple returned it. Store it in your inbox to process the
    /// notification later, the same way as a pushed one.
    /// </summary>
    public required string SignedPayload { get; init; }

    /// <summary>The attempts of Apple to send the notification. Can be empty.</summary>
    public IReadOnlyList<NotificationSendAttempt> SendAttempts { get; init; } = [];

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Notification = ").Append(Notification);
        return true;
    }
}

/// <summary>A history record that failed verification or was not well formed. It holds no payload.</summary>
public sealed record AppStoreNotificationHistoryFailure
{
    /// <summary>The zero-based position of the record on its page.</summary>
    public int Index { get; init; }

    /// <summary>The zero-based number of the page. It is always 0 for <see cref="AppStoreNotificationHistory.GetPageAsync"/>.</summary>
    public int PageNumber { get; init; }

    /// <summary>Why the record was rejected.</summary>
    public VerificationFailure Reason { get; init; }

    /// <summary>The attempts of Apple to send the notification. Can be empty.</summary>
    public IReadOnlyList<NotificationSendAttempt> SendAttempts { get; init; } = [];
}

/// <summary>One result of <see cref="AppStoreNotificationHistory.GetAllAsync"/>: a notification or a failure.</summary>
public sealed record AppStoreNotificationHistoryResult
{
    /// <summary>The verified notification. It is <see langword="null"/> when <see cref="Failure"/> is set.</summary>
    public AppStoreNotificationHistoryItem? Item { get; init; }

    /// <summary>The failure. It is <see langword="null"/> when <see cref="Item"/> is set.</summary>
    public AppStoreNotificationHistoryFailure? Failure { get; init; }
}

/// <summary>One page of recovered notifications.</summary>
public sealed record AppStoreNotificationHistoryPage
{
    /// <summary>The verified notifications of this page, in the order Apple returned them.</summary>
    public required IReadOnlyList<AppStoreNotificationHistoryItem> Items { get; init; }

    /// <summary>The records of this page that failed verification or were not well formed.</summary>
    public IReadOnlyList<AppStoreNotificationHistoryFailure> Failures { get; init; } = [];

    /// <summary><see langword="true"/> when more pages are available.</summary>
    public bool HasMore { get; init; }

    /// <summary>Put this token in <see cref="NotificationHistoryRequest.PaginationToken"/> to get the next page.</summary>
    public string? PaginationToken { get; init; }
}

/// <summary>
/// Recovers notifications that your server missed. It reads the notification history and passes
/// each signed payload through <see cref="IAppStoreNotificationParser"/>, so a recovered
/// notification gets the same verification as a pushed one and has the same type.
/// </summary>
/// <remarks>
/// A payload that fails verification or is not well formed does not stop the call. It goes in
/// <see cref="AppStoreNotificationHistoryPage.Failures"/> (reason and send attempts, never the
/// payload), and the good notifications of the page are still returned. A transient error
/// (<see cref="StoreApiException"/>) and cancellation still throw. Deduplicate on <see cref="StoreNotification.NotificationId"/>: Apple
/// can list a notification that your server already got.
/// </remarks>
public sealed class AppStoreNotificationHistory
{
    private readonly AppStoreServerApiClient client;
    private readonly IAppStoreNotificationParser parser;

    /// <summary>Creates the service.</summary>
    /// <param name="client">The App Store Server API client.</param>
    /// <param name="parser">The notification parser.</param>
    public AppStoreNotificationHistory(AppStoreServerApiClient client, IAppStoreNotificationParser parser)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(parser);

        this.client = client;
        this.parser = parser;
    }

    /// <summary>Gets one page of the notification history and verifies every notification on it.</summary>
    /// <param name="environment">The environment to call.</param>
    /// <param name="request">The time span, the filters and the page token.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The verified notifications, the failed records and the paging data.</returns>
    /// <exception cref="ArgumentException">The request is not valid; see <see cref="AppStoreServerApiClient.GetNotificationHistoryAsync"/>.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The API credentials are not set.</exception>
    public async Task<AppStoreNotificationHistoryPage> GetPageAsync(
        StoreEnvironment environment,
        NotificationHistoryRequest request,
        CancellationToken ct = default)
    {
        var response = await client.GetNotificationHistoryAsync(environment, request, ct).ConfigureAwait(false);
        var items = new List<AppStoreNotificationHistoryItem>(response.NotificationHistory.Count);
        var failures = new List<AppStoreNotificationHistoryFailure>();
        for (var index = 0; index < response.NotificationHistory.Count; index++)
        {
            var record = response.NotificationHistory[index];
            IReadOnlyList<NotificationSendAttempt> attempts = record.SendAttempts ?? [];
            try
            {
                var notification = await parser.ParseAsync(record.SignedPayload, ct).ConfigureAwait(false);
                items.Add(new AppStoreNotificationHistoryItem
                {
                    Notification = notification,
                    SignedPayload = record.SignedPayload,
                    SendAttempts = attempts,
                });
            }
            catch (SignatureVerificationException e)
            {
                failures.Add(new AppStoreNotificationHistoryFailure { Index = index, Reason = e.Failure, SendAttempts = attempts });
            }
        }

        return new AppStoreNotificationHistoryPage
        {
            Items = items,
            Failures = failures,
            HasMore = response.HasMore,
            PaginationToken = response.PaginationToken,
        };
    }

    /// <summary>
    /// Gets every page of the notification history, one after the other. Stops when
    /// <see cref="NotificationHistoryResponse.HasMore"/> is false.
    /// </summary>
    /// <param name="environment">The environment to call.</param>
    /// <param name="request">The time span and the filters. A page token in it starts at that page.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The notifications and the failed records, page by page.</returns>
    /// <exception cref="ArgumentException">The request is not valid.</exception>
    /// <exception cref="StoreApiException">A request failed, or Apple said there are more pages and gave no token.</exception>
    /// <exception cref="StoreConfigurationException">The API credentials are not set.</exception>
    public async IAsyncEnumerable<AppStoreNotificationHistoryResult> GetAllAsync(
        StoreEnvironment environment,
        NotificationHistoryRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var current = request;
        for (var pageNumber = 0; ; pageNumber++)
        {
            var page = await GetPageAsync(environment, current, ct).ConfigureAwait(false);
            foreach (var item in page.Items)
            {
                yield return new AppStoreNotificationHistoryResult { Item = item };
            }

            foreach (var failure in page.Failures)
            {
                yield return new AppStoreNotificationHistoryResult { Failure = failure with { PageNumber = pageNumber } };
            }

            if (!page.HasMore)
            {
                yield break;
            }

            if (string.IsNullOrEmpty(page.PaginationToken))
            {
                throw new StoreApiException(
                    Store.AppStore,
                    "App Store Server API Get Notification History said that more pages exist, but gave no pagination token.",
                    isTransient: false);
            }

            current = current with { PaginationToken = page.PaginationToken };
        }
    }
}
