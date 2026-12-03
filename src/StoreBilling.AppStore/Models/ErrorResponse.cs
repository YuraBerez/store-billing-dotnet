namespace StoreBilling.AppStore.Models;

/// <summary>The error body of the App Store Server API.</summary>
internal sealed record ErrorResponse
{
    public long? ErrorCode { get; init; }

    public string? ErrorMessage { get; init; }
}
