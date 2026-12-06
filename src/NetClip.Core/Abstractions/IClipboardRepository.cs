using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

public interface IClipboardRepository
{
    Task InitializeAsync(CancellationToken ct = default);
    Task<ClipboardEntry> UpsertAsync(ClipboardEntry entry, CancellationToken ct = default);
    Task<ClipboardEntry> UpsertAsync(ClipboardEntry entry, bool promoteOnDuplicate, CancellationToken ct = default)
        => UpsertAsync(entry, ct);
    Task<IReadOnlyList<ClipboardEntry>> QueryAsync(ClipboardQuery query, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetTopSourceAppsAsync(int maxCount = 12, CancellationToken ct = default);
    Task<ClipboardEntry?> GetByIdAsync(long id, CancellationToken ct = default);
    Task<ClipboardStats> GetStatsAsync(CancellationToken ct = default);
    Task SetPinnedAsync(long id, bool isPinned, CancellationToken ct = default);
    Task SetNeverAutoDeleteAsync(long id, bool neverAutoDelete, CancellationToken ct = default);
    Task SetHotkeyGestureAsync(long id, string? hotkeyGesture, CancellationToken ct = default);
    Task<IReadOnlyList<ClipboardEntry>> GetEntriesWithHotkeysAsync(CancellationToken ct = default);
    Task SetGroupAsync(long id, long? groupId, CancellationToken ct = default);
    Task TouchLastUsedAsync(long id, DateTimeOffset usedAtUtc, bool incrementPasteCount = false, CancellationToken ct = default);
    Task<ClipboardEntry?> UpdateTextEntryAsync(
        long id,
        string newText,
        string newPreviewText,
        string newContentHash,
        SemanticClipKind newSemanticKind,
        long newByteSize,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct = default);
    Task<ClipboardEntry?> UpdatePreviewTextAsync(long id, string newPreviewText, CancellationToken ct = default);
    Task SetAliasAsync(long id, string? alias, CancellationToken ct = default) => Task.CompletedTask;
    Task<ClipboardEntry?> UpdateFilePathsAsync(long id, IReadOnlyList<string> filePaths, string newPreviewText, string newContentHash, long newByteSize, CancellationToken ct = default) => Task.FromResult<ClipboardEntry?>(null);
    Task<string?> DeleteAsync(long id, CancellationToken ct = default);
    Task<ClipboardEntry> RestoreAsync(ClipboardEntry entry, IReadOnlyList<ClipboardFormatData> formats, CancellationToken ct = default);
    Task<int> GetUnprotectedCountAsync(CancellationToken ct = default);
    Task<(int DeletedCount, IReadOnlyList<string> RemovedImagePaths)> ClearUnpinnedAsync(CancellationToken ct = default);
    Task<(int DeletedCount, IReadOnlyList<string> RemovedImagePaths)> PruneExpiredAsync(DateTimeOffset olderThanUtc, CancellationToken ct = default);
    Task<IReadOnlyList<string>> PruneOverflowAsync(int maxUnpinnedItems, CancellationToken ct = default);
    Task<bool> IsImageReferencedAsync(string imagePath, CancellationToken ct = default);
    Task<IReadOnlySet<string>> GetReferencedImagePathsAsync(CancellationToken ct = default);

    // Independent Copy Buffers (slots 1..3)
    Task<IReadOnlyList<CopyBufferItem>> GetCopyBuffersAsync(CancellationToken ct = default);
    Task<CopyBufferItem> SaveCopyBufferAsync(int slot, string textContent, string previewText, DateTimeOffset updatedAtUtc, CancellationToken ct = default);
    Task ClearCopyBufferAsync(int slot, CancellationToken ct = default);

    // Database Maintenance
    Task<DatabaseMaintenanceResult> VacuumAsync(CancellationToken ct = default);
    Task<long> GetDatabaseSizeBytesAsync(CancellationToken ct = default);

    // Multi-format rich payloads (CF_HTML / CF_RTF)
    Task SaveFormatsAsync(long entryId, IReadOnlyList<ClipboardFormatData> formats, CancellationToken ct = default);
    Task<IReadOnlyList<ClipboardFormatData>> GetFormatsAsync(long entryId, CancellationToken ct = default);

    // Custom Groups & Auto-Classification Rules
    Task<IReadOnlyList<ClipGroup>> GetGroupsAsync(CancellationToken ct = default);
    Task<ClipGroup> CreateGroupAsync(string name, string description, string iconKey, string accentKind, CancellationToken ct = default);
    Task RenameGroupAsync(long groupId, string newName, CancellationToken ct = default) => Task.CompletedTask;
    Task DeleteGroupAsync(long groupId, CancellationToken ct = default);
    Task<IReadOnlyList<AutoRule>> GetAutoRulesAsync(CancellationToken ct = default);
    Task<AutoRule> CreateAutoRuleAsync(AutoRule rule, CancellationToken ct = default);
    Task UpdateAutoRuleAsync(AutoRule rule, CancellationToken ct = default) => Task.CompletedTask;
    Task SetAutoRuleEnabledAsync(long ruleId, bool isEnabled, CancellationToken ct = default);
    Task DeleteAutoRuleAsync(long ruleId, CancellationToken ct = default);
}
