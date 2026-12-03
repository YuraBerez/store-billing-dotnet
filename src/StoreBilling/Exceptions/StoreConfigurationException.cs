namespace StoreBilling;

/// <summary>The library is not configured for the requested operation.</summary>
public sealed class StoreConfigurationException : StoreBillingException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message. It never contains a token, a key or a payload.</param>
    public StoreConfigurationException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with an inner exception.</summary>
    /// <param name="message">The message. It never contains a token, a key or a payload.</param>
    /// <param name="innerException">The cause.</param>
    public StoreConfigurationException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
