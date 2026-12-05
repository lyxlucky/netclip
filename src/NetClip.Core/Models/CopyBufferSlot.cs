namespace NetClip.Core.Models;

public sealed record CopyBufferItem
{
    public int Slot { get; init; } // 1, 2, or 3
    public string? TextContent { get; init; }
    public string PreviewText { get; init; } = string.Empty;
    public DateTimeOffset? UpdatedAtUtc { get; init; }

    public bool IsEmpty => string.IsNullOrEmpty(TextContent);
}

public sealed record DataImportResult(
    int ImportedEntries,
    int SkippedDuplicates,
    int ImportedGroups,
    int ImportedImages);

public sealed record DatabaseMaintenanceResult(
    long SizeBeforeBytes,
    long SizeAfterBytes,
    int CleanedOrphanImages = 0,
    long ReclaimedImageBytes = 0)
{
    public long ReclaimedBytes => Math.Max(0, SizeBeforeBytes - SizeAfterBytes);
}
