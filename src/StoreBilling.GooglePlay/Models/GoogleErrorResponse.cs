namespace StoreBilling.GooglePlay.Models;

/// <summary>The error body of a Google API (<c>{ "error": { "code", "message", "status", "errors" } }</c>).</summary>
internal sealed record GoogleErrorResponse
{
    public GoogleError? Error { get; init; }
}

internal sealed record GoogleError
{
    public int? Code { get; init; }

    public string? Status { get; init; }

    public IReadOnlyList<GoogleErrorDetail?>? Errors { get; init; }
}

internal sealed record GoogleErrorDetail
{
    public string? Domain { get; init; }

    public string? Reason { get; init; }
}
