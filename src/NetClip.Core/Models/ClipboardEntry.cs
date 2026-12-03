namespace NetClip.Core.Models;

public sealed record ClipboardEntry
{
    public long Id { get; init; }
    public ClipboardContentType ContentType { get; init; }
    public string ContentHash { get; init; } = string.Empty;
    public string? TextContent { get; init; }
    public string PreviewText { get; init; } = string.Empty;
    public string? ImagePath { get; init; }
    public int? ImageWidth { get; init; }
    public int? ImageHeight { get; init; }
    public IReadOnlyList<string> FilePaths { get; init; } = Array.Empty<string>();
    public long ByteSize { get; init; }
    public string? SourceApp { get; init; }
    public bool IsPinned { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset LastUsedAtUtc { get; init; }
}
