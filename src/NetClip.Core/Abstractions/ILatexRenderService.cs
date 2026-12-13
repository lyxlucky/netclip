using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.Core.Abstractions;

public interface ILatexRenderService
{
    Task<LatexRenderResult> RenderToPngAsync(
        string latexExpression,
        LatexRenderOptions options,
        CancellationToken ct = default);
}

public sealed class NullLatexRenderService : ILatexRenderService
{
    public static NullLatexRenderService Instance { get; } = new();

    private NullLatexRenderService()
    {
    }

    public Task<LatexRenderResult> RenderToPngAsync(
        string latexExpression,
        LatexRenderOptions options,
        CancellationToken ct = default)
        => Task.FromResult(LatexRenderResult.Failure(
            UserErrorMessageMapper.Default.MapLatexError(LatexErrorKind.RenderFailed),
            errorKind: LatexErrorKind.RenderFailed));
}
