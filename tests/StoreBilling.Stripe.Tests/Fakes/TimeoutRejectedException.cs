// A local stand-in for the exception that a Polly timeout strategy throws. The SDK matches the
// type by its full name and has no Polly dependency, so the test project defines its own type.
namespace Polly.Timeout;

internal sealed class TimeoutRejectedException : Exception
{
    public TimeoutRejectedException()
        : base("The operation did not complete within the allowed time.")
    {
    }
}
