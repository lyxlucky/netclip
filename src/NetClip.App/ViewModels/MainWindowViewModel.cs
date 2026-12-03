using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.App.ViewModels;

public enum HistoryFilterTab
{
    All = 0,
    Text = 1,
    Image = 2,
    Files = 3,
    Pinned = 4
}

public sealed class PasteActionRequestedEventArgs : EventArgs
{
    public bool AutoPaste { get; }
    public PasteActionRequestedEventArgs(bool autoPaste) => AutoPaste = autoPaste;
}

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly IClipboardHistoryService _historyService;
    private readonly IImageStorageService _imageStorage;
    private readonly Action<Action> _uiPost;
    private readonly TimeProvider _timeProvider;
    private readonly int _searchDebounceMs;

    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _statusCts;
    private bool _disposed;

    public ObservableCollection<ClipboardEntryViewModel> Entries { get; } = new();

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private HistoryFilterTab _activeFilter = HistoryFilterTab.All;

    [ObservableProperty]
    private ClipboardEntryViewModel? _selectedEntry;

    [ObservableProperty]
    private bool _isPreviewOpen;

    [ObservableProperty]
    private bool _isCapturePaused;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _hasStatusMessage;

    [ObservableProperty]
    private int _allCount;

    [ObservableProperty]
    private int _textCount;

    [ObservableProperty]
    private int _imageCount;

    [ObservableProperty]
    private int _filesCount;

    [ObservableProperty]
    private int _pinnedCount;

    [ObservableProperty]
    private string _hotkeyHint = "Alt+V";

    public bool HasSearchText => !string.IsNullOrEmpty(SearchText);
    public bool IsEmpty => Entries.Count == 0;
    public bool IsFilterAll => ActiveFilter == HistoryFilterTab.All;
    public bool IsFilterText => ActiveFilter == HistoryFilterTab.Text;
    public bool IsFilterImage => ActiveFilter == HistoryFilterTab.Image;
    public bool IsFilterFiles => ActiveFilter == HistoryFilterTab.Files;
    public bool IsFilterPinned => ActiveFilter == HistoryFilterTab.Pinned;

    public event EventHandler<PasteActionRequestedEventArgs>? HideAndPasteRequested;
    public event EventHandler? OpenSettingsRequested;

    public MainWindowViewModel(
        IClipboardHistoryService historyService,
        IImageStorageService imageStorage,
        Action<Action>? uiPost = null,
        TimeProvider? timeProvider = null,
        int searchDebounceMs = 110)
    {
        _historyService = historyService;
        _imageStorage = imageStorage;
        _uiPost = uiPost ?? (action => action());
        _timeProvider = timeProvider ?? TimeProvider.System;
        _searchDebounceMs = searchDebounceMs;

        SyncFromSettings(_historyService.CurrentSettings);

        _historyService.HistoryChanged += OnHistoryChanged;
        _historyService.SettingsChanged += OnSettingsChanged;
    }

    partial void OnSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchText));
        ScheduleSearchRefresh();
    }

    partial void OnActiveFilterChanged(HistoryFilterTab value)
    {
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterText));
        OnPropertyChanged(nameof(IsFilterImage));
        OnPropertyChanged(nameof(IsFilterFiles));
        OnPropertyChanged(nameof(IsFilterPinned));
        _ = RefreshAsync();
    }

    public async Task RefreshAsync(CancellationToken ct = default, bool preserveSelection = false)
    {
        var query = new ClipboardQuery
        {
            SearchText = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(),
            ContentType = ActiveFilter switch
            {
                HistoryFilterTab.Text => ClipboardContentType.Text,
                HistoryFilterTab.Image => ClipboardContentType.Image,
                HistoryFilterTab.Files => ClipboardContentType.Files,
                _ => null
            },
            PinnedOnly = ActiveFilter == HistoryFilterTab.Pinned,
            Limit = 250
        };

        var items = await _historyService.QueryAsync(query, ct).ConfigureAwait(false);
        var stats = await _historyService.GetStatsAsync(ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested)
        {
            return;
        }

        _uiPost(() =>
        {
            if (_disposed) return;

            var previousId = preserveSelection ? SelectedEntry?.Id : null;
            foreach (var old in Entries)
            {
                old.Dispose();
            }

            Entries.Clear();
            var now = _timeProvider.GetUtcNow();
            for (var i = 0; i < items.Count; i++)
            {
                var entry = items[i];
                var fullImagePath = !string.IsNullOrWhiteSpace(entry.ImagePath)
                    ? _imageStorage.GetFullPath(entry.ImagePath)
                    : null;
                Entries.Add(new ClipboardEntryViewModel(entry, fullImagePath, i + 1, now));
            }

            AllCount = stats.TotalCount;
            TextCount = stats.TextCount;
            ImageCount = stats.ImageCount;
            FilesCount = stats.FilesCount;
            PinnedCount = stats.PinnedCount;

            if (previousId.HasValue)
            {
                SelectedEntry = Entries.FirstOrDefault(e => e.Id == previousId.Value) ?? Entries.FirstOrDefault();
            }
            else
            {
                SelectedEntry = Entries.FirstOrDefault();
            }

            if (SelectedEntry is null)
            {
                IsPreviewOpen = false;
            }

            OnPropertyChanged(nameof(IsEmpty));
        });
    }

    public void MoveSelection(int delta)
    {
        if (Entries.Count == 0)
        {
            return;
        }

        var currentIndex = SelectedEntry is not null ? Entries.IndexOf(SelectedEntry) : -1;
        var nextIndex = currentIndex < 0
            ? (delta > 0 ? 0 : Entries.Count - 1)
            : Math.Clamp(currentIndex + delta, 0, Entries.Count - 1);

        SelectedEntry = Entries[nextIndex];
    }

    [RelayCommand]
    private void SetFilter(string tabName)
    {
        if (Enum.TryParse<HistoryFilterTab>(tabName, ignoreCase: true, out var tab))
        {
            ActiveFilter = tab;
        }
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = string.Empty;
    }

    [RelayCommand]
    private void TogglePreview()
    {
        if (SelectedEntry is null)
        {
            IsPreviewOpen = false;
            return;
        }

        IsPreviewOpen = !IsPreviewOpen;
    }

    [RelayCommand]
    private void OpenSettings()
    {
        OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task PasteSelectedAsync()
    {
        await ActivateEntryAsync(SelectedEntry, allowAutoPaste: true);
    }

    [RelayCommand]
    private async Task CopyOnlySelectedAsync()
    {
        await ActivateEntryAsync(SelectedEntry, allowAutoPaste: false);
    }

    [RelayCommand]
    private async Task ActivateEntryItemAsync(ClipboardEntryViewModel? entry)
    {
        await ActivateEntryAsync(entry ?? SelectedEntry, allowAutoPaste: true);
    }

    [RelayCommand]
    private async Task CopyOnlyEntryItemAsync(ClipboardEntryViewModel? entry)
    {
        await ActivateEntryAsync(entry ?? SelectedEntry, allowAutoPaste: false);
    }

    public async Task ActivateEntryAsync(ClipboardEntryViewModel? entry, bool allowAutoPaste)
    {
        if (entry is null)
        {
            return;
        }

        SelectedEntry = entry;
        var ok = await _historyService.CopyToClipboardAsync(entry.Model);
        if (!ok)
        {
            ShowTransientStatus("⚠️ 写入剪贴板失败（文件或图片可能已被移除）");
            return;
        }

        var shouldAutoPaste = allowAutoPaste && _historyService.CurrentSettings.AutoPasteOnSelect;
        if (!shouldAutoPaste)
        {
            ShowTransientStatus("✅ 已复制到剪贴板");
        }

        HideAndPasteRequested?.Invoke(this, new PasteActionRequestedEventArgs(shouldAutoPaste));
    }

    public async Task QuickPasteByIndexAsync(int oneBasedIndex, bool allowAutoPaste = true)
    {
        var idx = oneBasedIndex - 1;
        if (idx >= 0 && idx < Entries.Count)
        {
            await ActivateEntryAsync(Entries[idx], allowAutoPaste);
        }
    }

    [RelayCommand]
    private async Task TogglePinAsync(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null)
        {
            return;
        }

        var nextPinned = !target.IsPinned;
        await _historyService.TogglePinAsync(target.Id, nextPinned);
        ShowTransientStatus(nextPinned ? "📌 已置顶保护" : "📍 已取消置顶");
    }

    [RelayCommand]
    private async Task DeleteEntryAsync(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null)
        {
            return;
        }

        await _historyService.DeleteAsync(target.Id);
        ShowTransientStatus("🗑️ 已删除条目");
    }

    [RelayCommand]
    private async Task ClearUnpinnedAsync()
    {
        var removed = await _historyService.ClearUnpinnedAsync();
        ShowTransientStatus(removed > 0 ? $"🧹 已清空 {removed} 条未置顶记录" : "✨ 没有可清空的未置顶记录");
    }

    [RelayCommand]
    private async Task ToggleCapturePausedAsync()
    {
        var nextCaptureEnabled = IsCapturePaused;
        var updated = _historyService.CurrentSettings with { CaptureEnabled = nextCaptureEnabled };
        await _historyService.UpdateSettingsAsync(updated);
        ShowTransientStatus(nextCaptureEnabled ? "▶️ 已恢复剪贴板监听" : "⏸️ 已暂停剪贴板监听");
    }

    private void ScheduleSearchRefresh()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;

        if (_searchDebounceMs <= 0)
        {
            _ = RefreshAsync(token);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_searchDebounceMs, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested)
                {
                    await RefreshAsync(token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    private void ShowTransientStatus(string message)
    {
        _statusCts?.Cancel();
        _statusCts?.Dispose();
        _statusCts = new CancellationTokenSource();
        var token = _statusCts.Token;

        _uiPost(() =>
        {
            StatusMessage = message;
            HasStatusMessage = true;
        });

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2200, token).ConfigureAwait(false);
                _uiPost(() =>
                {
                    if (!token.IsCancellationRequested)
                    {
                        HasStatusMessage = false;
                        StatusMessage = string.Empty;
                    }
                });
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        _ = RefreshAsync();
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        _uiPost(() => SyncFromSettings(settings));
    }

    private void SyncFromSettings(AppSettings settings)
    {
        IsCapturePaused = !settings.CaptureEnabled;
        HotkeyHint = settings.FormatHotkeyDisplay();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _historyService.HistoryChanged -= OnHistoryChanged;
        _historyService.SettingsChanged -= OnSettingsChanged;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _statusCts?.Cancel();
        _statusCts?.Dispose();
        foreach (var e in Entries)
        {
            e.Dispose();
        }
        Entries.Clear();
    }
}
