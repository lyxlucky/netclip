namespace NetClip.Core.Models;

public enum SearchMatchMode
{
    Contains = 0,
    Wildcard = 1,
    Regex = 2
}

public enum ClipboardSortOrder
{
    RecentUsed = 0,
    CreatedNewest = 1,
    MostPasted = 2
}

public sealed record ClipboardQuery
{
    public string? SearchText { get; init; }
    public SearchMatchMode MatchMode { get; init; } = SearchMatchMode.Contains;
    public bool CaseSensitive { get; init; }
    public ClipboardContentType? ContentType { get; init; }
    public IReadOnlyList<SemanticClipKind>? SemanticKinds { get; init; }
    public long? GroupId { get; init; }
    public bool PinnedOnly { get; init; }
    public bool FromLanOnly { get; init; }
    public string? SourceApp { get; init; }
    public DateTimeOffset? SinceUtc { get; init; }
    public bool RichFormatOnly { get; init; }
    public bool HasHotkeyOnly { get; init; }
    public ClipboardSortOrder SortOrder { get; init; } = ClipboardSortOrder.RecentUsed;
    public bool IgnorePinnedPriority { get; init; }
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
    int TextLinkCount = 0,
    int TodayCount = 0,
    int LanReceivedCount = 0,
    long ImageCacheBytes = 0,
    int LinkCount = 0,
    int LatexCount = 0);
