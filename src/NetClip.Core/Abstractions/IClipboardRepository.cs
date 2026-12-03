using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

public interface IClipboardRepository
{
    Task InitializeAsync(CancellationToken ct = default);
    Task<ClipboardEntry> UpsertAsync(ClipboardEntry entry, CancellationToken ct = default);
    Task<IReadOnlyList<ClipboardEntry>> QueryAsync(ClipboardQuery query, CancellationToken ct = default);
    Task<ClipboardEntry?> GetByIdAsync(long id, CancellationToken ct = default);
    Task<ClipboardStats> GetStatsAsync(CancellationToken ct = default);
    Task SetPinnedAsync(long id, bool isPinned, CancellationToken ct = default);
    Task TouchLastUsedAsync(long id, DateTimeOffset usedAtUtc, CancellationToken ct = default);
    Task<ClipboardEntry?> UpdateTextEntryAsync(
        long id,
        string newText,
        string newPreviewText,
        string newContentHash,
        long newByteSize,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct = default);
    Task<ClipboardEntry?> UpdatePreviewTextAsync(long id, string newPreviewText, CancellationToken ct = default);
    Task<string?> DeleteAsync(long id, CancellationToken ct = default);
    Task<(int DeletedCount, IReadOnlyList<string> RemovedImagePaths)> ClearUnpinnedAsync(CancellationToken ct = default);
    Task<IReadOnlyList<string>> PruneOverflowAsync(int maxUnpinnedItems, CancellationToken ct = default);
    Task<bool> IsImageReferencedAsync(string imagePath, CancellationToken ct = default);
}
