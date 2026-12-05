namespace NetClip.Core.Models;

public sealed record ClipboardPayload
{
    public ClipboardContentType ContentType { get; init; }
    public string? TextContent { get; init; }
    public byte[]? ImagePngBytes { get; init; }
    public int? ImageWidth { get; init; }
    public int? ImageHeight { get; init; }
    public IReadOnlyList<string> FilePaths { get; init; } = Array.Empty<string>();
    public IReadOnlyList<ClipboardFormatData> AdditionalFormats { get; init; } = Array.Empty<ClipboardFormatData>();
    public string? SourceApp { get; init; }
    public bool AllowLanBroadcast { get; init; } = true;

    public bool IsEmpty => ContentType switch
    {
        ClipboardContentType.Text => string.IsNullOrWhiteSpace(TextContent),
        ClipboardContentType.Image => ImagePngBytes is null || ImagePngBytes.Length == 0,
        ClipboardContentType.Files => FilePaths.Count == 0,
        _ => true
    };
}
