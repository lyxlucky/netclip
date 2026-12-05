namespace NetClip.Core.Models;

public enum SearchMatchMode
{
    Contains = 0,
    Wildcard = 1,
    Regex = 2
}

public sealed record ClipboardQuery
{
    public string? SearchText { get; init; }
    public SearchMatchMode MatchMode { get; init; } = SearchMatchMode.Contains;
    public ClipboardContentType? ContentType { get; init; }
    public IReadOnlyList<SemanticClipKind>? SemanticKinds { get; init; }
    public long? GroupId { get; init; }
    public bool PinnedOnly { get; init; }
    public int Limit { get; init; } = 200;
    public int Offset { get; init; } = 0;
}

public sealed record ClipboardStats(
    int TotalCount,
    int TextCount,
    int ImageCount,
    int FilesCount,
    int PinnedCount,
    int CodeJsonCount = 0,
    int CliCount = 0,
    int TextLinkCount = 0);
