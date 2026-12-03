namespace StoreBilling;

/// <summary>Signed data from a store failed verification.</summary>
public sealed class SignatureVerificationException : StoreBillingException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="failure">The reason.</param>
    /// <param name="message">The message. It never contains a token, a key or a payload.</param>
    /// <param name="inner">The cause, if any.</param>
    public SignatureVerificationException(VerificationFailure failure, string message, Exception? inner = null)
        : base(message, inner) => Failure = failure;

    /// <summary>The reason the verification failed.</summary>
    public VerificationFailure Failure { get; }
}
