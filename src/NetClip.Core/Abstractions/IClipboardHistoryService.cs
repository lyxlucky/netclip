using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

public interface IClipboardHistoryService
{
    event EventHandler? HistoryChanged;
    event EventHandler<AppSettings>? SettingsChanged;

    AppSettings CurrentSettings { get; }
    DateTimeOffset? CapturePausedUntilUtc { get; }
    long HistoryVersion => 0;

    Task InitializeAsync(CancellationToken ct = default);
    Task<ClipboardEntry?> CaptureCurrentClipboardAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ClipboardEntry>> QueryAsync(ClipboardQuery query, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetTopSourceAppsAsync(int maxCount = 12, CancellationToken ct = default);
    Task<IReadOnlyList<ClipboardFormatData>> GetEntryFormatsAsync(long entryId, CancellationToken ct = default);
    Task<ClipboardStats> GetStatsAsync(CancellationToken ct = default);
    Task<bool> CopyToClipboardAsync(
        ClipboardEntry entry,
        bool countAsPaste = true,
        bool forcePlainText = false,
        string? textOverride = null,
        CancellationToken ct = default);
    Task<bool> CopyTransientTextAsync(string text, CancellationToken ct = default);
    Task<bool> CopySensitiveTransientTextAsync(string text, CancellationToken ct = default)
        => CopyTransientTextAsync(text, ct);
    Task<bool> CopyTransientImageAsync(byte[] pngBytes, int width, int height, CancellationToken ct = default)
        => Task.FromResult(false);
    Task<ClipboardEntry?> UpdateEntryContentAsync(long id, string newContent, CancellationToken ct = default);
    Task<ClipboardEntry?> CreateManualTextClipAsync(
        string textContent,
        string? alias = null,
        long? groupId = null,
        bool isPinned = false,
        bool neverAutoDelete = false,
        string? hotkeyGesture = null,
        CancellationToken ct = default);
    Task<ClipboardEntry?> UpdateEntryPropertiesAsync(
        long id,
        string? newTextContent,
        string? alias,
        long? groupId,
        bool isPinned,
        bool neverAutoDelete,
        string? hotkeyGesture,
        CancellationToken ct = default);
    Task<ClipboardEntry?> UpdateEntryFilePathsAsync(long id, IReadOnlyList<string> newFilePaths, CancellationToken ct = default);
    Task<ClipboardEntry?> IngestLanClipAsync(
        ClipboardPayload payload,
        string originDeviceName,
        string originDeviceIp,
        CancellationToken ct = default);
    Task TogglePinAsync(long id, bool isPinned, CancellationToken ct = default);
    Task ToggleNeverAutoDeleteAsync(long id, bool neverAutoDelete, CancellationToken ct = default);
    Task SetEntryHotkeyAsync(long id, string? hotkeyGesture, CancellationToken ct = default);
    Task<IReadOnlyList<ClipboardEntry>> GetEntriesWithHotkeysAsync(CancellationToken ct = default);
    Task<ClipboardEntry?> GetByIdAsync(long id, CancellationToken ct = default);
    Task AssignGroupAsync(long entryId, long? groupId, CancellationToken ct = default);
    Task BatchAssignGroupAsync(IEnumerable<long> entryIds, long? groupId, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
    Task BatchDeleteAsync(IEnumerable<long> entryIds, CancellationToken ct = default);
    Task<DeletedEntrySnapshot?> DeleteWithUndoAsync(long id, TimeSpan? imageGracePeriod = null, CancellationToken ct = default);
    Task<IReadOnlyList<DeletedEntrySnapshot>> BatchDeleteWithUndoAsync(IEnumerable<long> entryIds, TimeSpan? imageGracePeriod = null, CancellationToken ct = default);
    Task<IReadOnlyList<ClipboardEntry>> RestoreDeletedEntriesAsync(IEnumerable<DeletedEntrySnapshot> snapshots, CancellationToken ct = default);
    Task<int> GetUnprotectedCountAsync(CancellationToken ct = default);
    Task<int> ClearUnpinnedAsync(CancellationToken ct = default);
    Task<int> PruneExpiredAsync(CancellationToken ct = default);
    Task<OrphanImageCleanupResult> CleanupOrphanImagesAsync(CancellationToken ct = default);
    Task<DatabaseMaintenanceResult> CompactDatabaseAsync(CancellationToken ct = default);
    Task<long> GetDatabaseSizeBytesAsync(CancellationToken ct = default);
    Task UpdateSettingsAsync(AppSettings settings, CancellationToken ct = default);
    void PauseCaptureFor(TimeSpan duration);
    void ResumeTemporaryPause();

    // Independent Copy Buffers (slots 1..3)
    Task<IReadOnlyList<CopyBufferItem>> GetCopyBuffersAsync(CancellationToken ct = default);
    Task<CopyBufferItem?> StoreCurrentClipboardToBufferAsync(int slot, CancellationToken ct = default);
    Task<CopyBufferItem?> StoreEntryToBufferAsync(int slot, ClipboardEntry entry, CancellationToken ct = default);
    Task<bool> PasteFromCopyBufferAsync(int slot, CancellationToken ct = default);
    Task ClearCopyBufferAsync(int slot, CancellationToken ct = default);

    Task<IReadOnlyList<ClipGroup>> GetGroupsAsync(CancellationToken ct = default);
    Task<ClipGroup> CreateGroupAsync(string name, string description, string iconKey = "folder", string accentKind = "secondary", CancellationToken ct = default);
    Task RenameGroupAsync(long groupId, string newName, CancellationToken ct = default) => Task.CompletedTask;
    Task DeleteGroupAsync(long groupId, CancellationToken ct = default);
    Task<IReadOnlyList<AutoRule>> GetAutoRulesAsync(CancellationToken ct = default);
    Task<AutoRule> CreateAutoRuleAsync(AutoRule rule, CancellationToken ct = default);
    Task UpdateAutoRuleAsync(AutoRule rule, CancellationToken ct = default) => Task.CompletedTask;
    Task ToggleAutoRuleAsync(long ruleId, bool isEnabled, CancellationToken ct = default);
    Task DeleteAutoRuleAsync(long ruleId, CancellationToken ct = default);
}
