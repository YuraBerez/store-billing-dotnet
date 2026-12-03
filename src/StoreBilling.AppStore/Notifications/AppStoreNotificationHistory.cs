using System.Runtime.CompilerServices;

namespace StoreBilling.AppStore;

/// <summary>One page of recovered notifications.</summary>
public sealed record AppStoreNotificationHistoryPage
{
    /// <summary>The verified notifications of this page, in the order Apple returned them.</summary>
    public required IReadOnlyList<AppStoreNotification> Notifications { get; init; }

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
/// A payload that fails verification stops the call with the exception of the parser. The page
/// is then not returned. Deduplicate on <see cref="StoreNotification.NotificationId"/>: Apple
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
    /// <returns>The verified notifications and the paging data.</returns>
    /// <exception cref="ArgumentException">The request is not valid; see <see cref="AppStoreServerApiClient.GetNotificationHistoryAsync"/>.</exception>
    /// <exception cref="StoreApiException">The request failed.</exception>
    /// <exception cref="StoreConfigurationException">The API credentials are not set.</exception>
    /// <exception cref="SignatureVerificationException">A notification failed a check.</exception>
    public async Task<AppStoreNotificationHistoryPage> GetPageAsync(
        StoreEnvironment environment,
        NotificationHistoryRequest request,
        CancellationToken ct = default)
    {
        var response = await client.GetNotificationHistoryAsync(environment, request, ct).ConfigureAwait(false);
        var notifications = new List<AppStoreNotification>(response.NotificationHistory.Count);
        foreach (var item in response.NotificationHistory)
        {
            notifications.Add(await parser.ParseAsync(item.SignedPayload, ct).ConfigureAwait(false));
        }

        return new AppStoreNotificationHistoryPage
        {
            Notifications = notifications,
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
    /// <returns>The verified notifications, page by page.</returns>
    /// <exception cref="ArgumentException">The request is not valid.</exception>
    /// <exception cref="StoreApiException">A request failed.</exception>
    /// <exception cref="StoreConfigurationException">The API credentials are not set.</exception>
    /// <exception cref="SignatureVerificationException">A notification failed a check.</exception>
    public async IAsyncEnumerable<AppStoreNotification> GetAllAsync(
        StoreEnvironment environment,
        NotificationHistoryRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var current = request;
        while (true)
        {
            var page = await GetPageAsync(environment, current, ct).ConfigureAwait(false);
            foreach (var notification in page.Notifications)
            {
                yield return notification;
            }

            if (!page.HasMore || string.IsNullOrEmpty(page.PaginationToken))
            {
                yield break;
            }

            current = current with { PaginationToken = page.PaginationToken };
        }
    }
}
