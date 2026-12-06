using NetClip.Core.Localization;
using NetClip.Core.Models;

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
        => Task.FromResult(LatexRenderResult.Failure(Loc.T(LKeys.Core_Latex_EngineNotInitialized)));
}
