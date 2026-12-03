namespace StoreBilling;

/// <summary>A call to a store API failed.</summary>
public sealed class StoreApiException : StoreBillingException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="store">The store that failed.</param>
    /// <param name="message">The message. It never contains a token, a key or a payload.</param>
    /// <param name="isTransient"><see langword="true"/> when a retry can succeed.</param>
    /// <param name="statusCode">The HTTP status code, if there was a response.</param>
    /// <param name="errorCode">The store error code, if any.</param>
    /// <param name="retryAfter">How long to wait before a retry, if the store said so.</param>
    /// <param name="inner">The cause, if any.</param>
    public StoreApiException(
        Store store,
        string message,
        bool isTransient,
        int? statusCode = null,
        string? errorCode = null,
        TimeSpan? retryAfter = null,
        Exception? inner = null)
        : base(message, inner)
    {
        Store = store;
        IsTransient = isTransient;
        StatusCode = statusCode;
        ErrorCode = errorCode;
        RetryAfter = retryAfter;
    }

    /// <summary>The store that failed.</summary>
    public Store Store { get; }

    /// <summary><see langword="true"/> when a retry can succeed.</summary>
    public bool IsTransient { get; }

    /// <summary>The HTTP status code, if there was a response.</summary>
    public int? StatusCode { get; }

    /// <summary>The store error code. App Store: the numeric code as text. Google Play: the error reason.</summary>
    public string? ErrorCode { get; }

    /// <summary>How long to wait before a retry, if the store said so.</summary>
    public TimeSpan? RetryAfter { get; }
}
