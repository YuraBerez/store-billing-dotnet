namespace StoreBilling.Tests.Exceptions;

public class ExceptionTests
{
    [Fact]
    public void SignatureVerificationException_keeps_the_failure_and_the_cause()
    {
        var inner = new InvalidOperationException("cause");

        var exception = new SignatureVerificationException(VerificationFailure.InvalidSignature, "bad signature", inner);

        Assert.IsAssignableFrom<StoreBillingException>(exception);
        Assert.Equal(VerificationFailure.InvalidSignature, exception.Failure);
        Assert.Equal("bad signature", exception.Message);
        Assert.Same(inner, exception.InnerException);
    }

    [Fact]
    public void StoreApiException_keeps_every_field()
    {
        var exception = new StoreApiException(
            Store.AppStore, "rate limited", isTransient: true, statusCode: 429, errorCode: "4290000", retryAfter: TimeSpan.FromSeconds(7));

        Assert.IsAssignableFrom<StoreBillingException>(exception);
        Assert.Equal(Store.AppStore, exception.Store);
        Assert.True(exception.IsTransient);
        Assert.Equal(429, exception.StatusCode);
        Assert.Equal("4290000", exception.ErrorCode);
        Assert.Equal(TimeSpan.FromSeconds(7), exception.RetryAfter);
    }

    [Fact]
    public void StoreApiException_optional_fields_default_to_null()
    {
        var exception = new StoreApiException(Store.GooglePlay, "network", isTransient: false);

        Assert.Null(exception.StatusCode);
        Assert.Null(exception.ErrorCode);
        Assert.Null(exception.RetryAfter);
        Assert.Null(exception.InnerException);
    }

    [Fact]
    public void StoreConfigurationException_has_message_constructors()
    {
        var inner = new InvalidOperationException();

        Assert.IsAssignableFrom<StoreBillingException>(new StoreConfigurationException("missing"));
        Assert.Same(inner, new StoreConfigurationException("missing", inner).InnerException);
    }
}
