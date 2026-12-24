namespace StoreBilling.Paddle.Models;

internal sealed record PaddleErrorResponse
{
    public PaddleError? Error { get; init; }

    public PaddleMeta? Meta { get; init; }
}

internal sealed record PaddleError
{
    public string? Type { get; init; }

    public string? Code { get; init; }
}
