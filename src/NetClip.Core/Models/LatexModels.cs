using NetClip.Core.Abstractions;

namespace NetClip.Core.Models;

public enum LatexMatchKind
{
    None = 0,
    StandaloneDelimited = 1,
    StandaloneBare = 2,
    EmbeddedInText = 3
}

public sealed record LatexSegment(
    bool IsFormula,
    bool IsDisplayMode,
    string RawText,
    string NormalizedFormula,
    int StartIndex,
    int Length);

public sealed record LatexDetectionResult(
    LatexMatchKind MatchKind,
    int ConfidenceScore,
    IReadOnlyList<LatexSegment> Segments,
    bool TruncatedByLimit,
    string? GuardReason = null)
{
    public static LatexDetectionResult Empty { get; } = new(
        LatexMatchKind.None,
        0,
        Array.Empty<LatexSegment>(),
        TruncatedByLimit: false,
        GuardReason: null);

    public bool HasLatex => MatchKind != LatexMatchKind.None && Segments.Any(s => s.IsFormula);
    public bool IsStandalone => MatchKind is LatexMatchKind.StandaloneDelimited or LatexMatchKind.StandaloneBare;
    public int FormulaCount => Segments.Count(s => s.IsFormula);
    public bool HasSafetyGuardWarning => !string.IsNullOrEmpty(GuardReason);
}

public enum LatexBackgroundMode
{
    Transparent = 0,
    ThemeSurface = 1,
    PaperLight = 2,
    PaperDark = 3
}

public sealed record LatexRenderOptions(
    float FontSize = 18f,
    float DpiScale = 2f,
    string ForegroundColorHex = "#191C1D",
    string? BackgroundColorHex = null,
    bool IsDisplayMode = true,
    int MaxWidthPixels = 1600,
    int PaddingPixels = 16);

public sealed record LatexRenderResult(
    bool Succeeded,
    byte[]? PngBytes,
    int PixelWidth,
    int PixelHeight,
    string? ErrorMessage,
    double ElapsedMs,
    LatexErrorKind? ErrorKind = null,
    int? ErrorLimit = null)
{
    public static LatexRenderResult Failure(
        string errorMessage,
        double elapsedMs = 0,
        LatexErrorKind? errorKind = null,
        int? errorLimit = null)
        => new(false, null, 0, 0, errorMessage, elapsedMs, errorKind, errorLimit);
}
