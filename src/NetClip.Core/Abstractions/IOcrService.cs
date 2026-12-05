namespace NetClip.Core.Abstractions;

public sealed record OcrExtractionResult(
    bool IsConfigured,
    bool Succeeded,
    string ExtractedText,
    int LineCount,
    string ProviderName,
    string? NoticeMessage = null);

/// <summary>
/// Pluggable offline OCR abstraction for image clipboard entries (Screen 08 / 22).
/// Default implementation is <see cref="PluggablePlaceholderOcrService"/> until an external
/// provider (e.g. PaddleOCR, Tesseract, or WinRT Windows.Media.Ocr) is registered.
/// </summary>
public interface IOcrService
{
    string ProviderName { get; }
    bool IsConfigured { get; }
    Task<OcrExtractionResult> RecognizeAsync(byte[] imageBytes, CancellationToken ct = default);
}

public sealed class PluggablePlaceholderOcrService : IOcrService
{
    public static PluggablePlaceholderOcrService Instance { get; } = new();

    public string ProviderName => "Pluggable OCR (未配置引擎)";
    public bool IsConfigured => false;

    public Task<OcrExtractionResult> RecognizeAsync(byte[] imageBytes, CancellationToken ct = default)
    {
        return Task.FromResult(new OcrExtractionResult(
            IsConfigured: false,
            Succeeded: false,
            ExtractedText: string.Empty,
            LineCount: 0,
            ProviderName: ProviderName,
            NoticeMessage: "已预留 IOcrService 可插拔接口，当前未挂载第三方离线 OCR 引擎。"));
    }
}
