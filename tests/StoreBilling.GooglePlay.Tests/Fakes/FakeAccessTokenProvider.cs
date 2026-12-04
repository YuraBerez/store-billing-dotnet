using StoreBilling.GooglePlay.Api;

namespace StoreBilling.GooglePlay.Tests.Fakes;

/// <summary>Returns a synthetic access token, or throws the prepared exception.</summary>
internal sealed class FakeAccessTokenProvider : IAccessTokenProvider
{
    public const string Token = "test-access-token-0001";

    public Exception? Failure { get; set; }

    public int Calls { get; private set; }

    public Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        Calls++;
        return Failure is null ? Task.FromResult(Token) : Task.FromException<string>(Failure);
    }
}
