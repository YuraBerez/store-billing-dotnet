namespace StoreBilling.AppStore;

/// <summary>One attempt of Apple to send a notification to your server.</summary>
public sealed record NotificationSendAttempt
{
    /// <summary>The time of the attempt, in milliseconds since the Unix epoch.</summary>
    public long AttemptDate { get; init; }

    /// <summary>The result, for example <c>SUCCESS</c>, <c>TIMED_OUT</c> or <c>CIRCULAR_REDIRECT</c>.</summary>
    public string? SendAttemptResult { get; init; }
}
