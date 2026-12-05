using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

public interface IClipboardHistoryService
{
    event EventHandler? HistoryChanged;
    event EventHandler<AppSettings>? SettingsChanged;

    AppSettings CurrentSettings { get; }
    DateTimeOffset? CapturePausedUntilUtc { get; }

    Task InitializeAsync(CancellationToken ct = default);
    Task<ClipboardEntry?> CaptureCurrentClipboardAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ClipboardEntry>> QueryAsync(ClipboardQuery query, CancellationToken ct = default);
    Task<ClipboardStats> GetStatsAsync(CancellationToken ct = default);
    Task<bool> CopyToClipboardAsync(
        ClipboardEntry entry,
        bool countAsPaste = true,
        bool forcePlainText = false,
        string? textOverride = null,
        CancellationToken ct = default);
    Task<bool> CopyTransientTextAsync(string text, CancellationToken ct = default);
    Task<ClipboardEntry?> UpdateEntryContentAsync(long id, string newContent, CancellationToken ct = default);
    Task TogglePinAsync(long id, bool isPinned, CancellationToken ct = default);
    Task ToggleNeverAutoDeleteAsync(long id, bool neverAutoDelete, CancellationToken ct = default);
    Task AssignGroupAsync(long entryId, long? groupId, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
    Task<int> ClearUnpinnedAsync(CancellationToken ct = default);
    Task UpdateSettingsAsync(AppSettings settings, CancellationToken ct = default);
    void PauseCaptureFor(TimeSpan duration);
    void ResumeTemporaryPause();

    Task<IReadOnlyList<ClipGroup>> GetGroupsAsync(CancellationToken ct = default);
    Task<ClipGroup> CreateGroupAsync(string name, string description, string iconKey = "folder", string accentKind = "secondary", CancellationToken ct = default);
    Task DeleteGroupAsync(long groupId, CancellationToken ct = default);
    Task<IReadOnlyList<AutoRule>> GetAutoRulesAsync(CancellationToken ct = default);
    Task<AutoRule> CreateAutoRuleAsync(AutoRule rule, CancellationToken ct = default);
    Task ToggleAutoRuleAsync(long ruleId, bool isEnabled, CancellationToken ct = default);
    Task DeleteAutoRuleAsync(long ruleId, CancellationToken ct = default);
}
