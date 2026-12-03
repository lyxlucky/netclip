using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

public interface IClipboardHistoryService
{
    event EventHandler? HistoryChanged;
    event EventHandler<AppSettings>? SettingsChanged;

    AppSettings CurrentSettings { get; }

    Task InitializeAsync(CancellationToken ct = default);
    Task<ClipboardEntry?> CaptureCurrentClipboardAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ClipboardEntry>> QueryAsync(ClipboardQuery query, CancellationToken ct = default);
    Task<ClipboardStats> GetStatsAsync(CancellationToken ct = default);
    Task<bool> CopyToClipboardAsync(ClipboardEntry entry, CancellationToken ct = default);
    Task<ClipboardEntry?> UpdateEntryContentAsync(long id, string newContent, CancellationToken ct = default);
    Task TogglePinAsync(long id, bool isPinned, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
    Task<int> ClearUnpinnedAsync(CancellationToken ct = default);
    Task UpdateSettingsAsync(AppSettings settings, CancellationToken ct = default);
}
