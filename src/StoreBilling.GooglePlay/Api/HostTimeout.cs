namespace StoreBilling.GooglePlay.Api;

/// <summary>
/// Recognizes a timeout that a handler added by the host throws. A host that adds a resilience
/// handler (for example a Polly timeout) gets an exception that is not an <see cref="HttpRequestException"/>.
/// The SDK has no Polly dependency, so the Polly type is matched by its full name.
/// </summary>
internal static class HostTimeout
{
    private const string PollyTimeoutRejected = "Polly.Timeout.TimeoutRejectedException";

    /// <summary>True for <see cref="TimeoutException"/> and for the Polly timeout rejection.</summary>
    internal static bool Is(Exception e) =>
        e is TimeoutException || e.GetType().FullName == PollyTimeoutRejected;
}
