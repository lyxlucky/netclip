using NetClip.Core.Localization;
using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

public sealed record OcrExtractionResult(
    bool IsConfigured,
    bool Succeeded,
    string ExtractedText,
    int LineCount,
    string ProviderName,
    string? NoticeMessage = null,
    bool FromCache = false,
    string? ErrorCode = null,
    double ElapsedMs = 0);

/// <summary>
/// Pluggable OCR abstraction for image clipboard entries (Screen 08 / 22).
/// Supports built-in Windows offline OCR as well as routed third-party cloud OCR providers.
/// </summary>
public interface IOcrService
{
    string ProviderName { get; }
    bool IsConfigured { get; }
    Task<OcrExtractionResult> RecognizeAsync(byte[] imageBytes, CancellationToken ct = default);
}

/// <summary>
/// Concrete pluggable OCR provider contract for cloud or local engines managed by <see cref="IOcrManagerService"/>.
/// </summary>
public interface IOcrProvider
{
    OcrProviderKind Kind { get; }
    string DisplayName { get; }
    bool IsConfigured(AppSettings settings);
    Task<OcrExtractionResult> RecognizeAsync(byte[] imageBytes, AppSettings settings, CancellationToken ct = default);
}

/// <summary>
/// High-level OCR router service managing active provider selection, session result caching,
/// and draft credential connection testing.
/// </summary>
public interface IOcrManagerService : IOcrService
{
    OcrProviderKind ActiveProviderKind { get; }
    string ActiveProviderShortName { get; }
    int CachedResultCount { get; }

    Task<OcrExtractionResult> RecognizeAsync(
        byte[] imageBytes,
        string? imageCacheKey = null,
        bool bypassCache = false,
        CancellationToken ct = default);

    Task<OcrConnectionTestResult> TestConnectionAsync(AppSettings draftSettings, CancellationToken ct = default);
    void ClearCache();
}

public sealed class PluggablePlaceholderOcrService : IOcrService
{
    public static PluggablePlaceholderOcrService Instance { get; } = new();

    public string ProviderName => Loc.T(LKeys.Core_Ocr_PlaceholderProviderName);
    public bool IsConfigured => false;

    public Task<OcrExtractionResult> RecognizeAsync(byte[] imageBytes, CancellationToken ct = default)
    {
        return Task.FromResult(new OcrExtractionResult(
            IsConfigured: false,
            Succeeded: false,
            ExtractedText: string.Empty,
            LineCount: 0,
            ProviderName: ProviderName,
            NoticeMessage: Loc.T(LKeys.Core_Ocr_PlaceholderNotice)));
    }
}
