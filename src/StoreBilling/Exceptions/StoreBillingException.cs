namespace StoreBilling;

/// <summary>The base class of every exception that StoreBilling throws on purpose.</summary>
public abstract class StoreBillingException : Exception
{
    /// <summary>Creates the exception.</summary>
    protected StoreBillingException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message. It never contains a token, a key or a payload.</param>
    protected StoreBillingException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and an inner exception.</summary>
    /// <param name="message">The message. It never contains a token, a key or a payload.</param>
    /// <param name="innerException">The cause.</param>
    protected StoreBillingException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
