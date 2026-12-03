using System.Collections.ObjectModel;
using System.Text.Encodings.Web;
using System.Text.Json;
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
    private bool _isEditing;

    [ObservableProperty]
    private string _editBufferText = string.Empty;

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

    [ObservableProperty]
    private string _targetAppName = string.Empty;

    [ObservableProperty]
    private bool _autoPasteOnSelect = true;

    [ObservableProperty]
    private AppThemeMode _themeMode = AppThemeMode.System;

    public bool HasSearchText => !string.IsNullOrEmpty(SearchText);
    public bool IsEmpty => Entries.Count == 0;
    public bool IsFilterAll => ActiveFilter == HistoryFilterTab.All;
    public bool IsFilterText => ActiveFilter == HistoryFilterTab.Text;
    public bool IsFilterImage => ActiveFilter == HistoryFilterTab.Image;
    public bool IsFilterFiles => ActiveFilter == HistoryFilterTab.Files;
    public bool IsFilterPinned => ActiveFilter == HistoryFilterTab.Pinned;

    public string CaptureMenuHeader => IsCapturePaused ? "▶️ 恢复剪贴板监听" : "⏸️ 暂停剪贴板监听";
    public string PreviewMenuHeader => IsPreviewOpen ? "👁️ 收起详情预览" : "👁️ 展开详情预览";
    public string AutoPasteMenuHeader => AutoPasteOnSelect ? "⚡ 自动粘贴：已开启" : "⚡ 自动粘贴：已关闭";
    public string ThemeMenuHeader => ThemeMode switch
    {
        AppThemeMode.Dark => "🌙 主题：深色模式（点击切换）",
        AppThemeMode.Light => "☀️ 主题：浅色模式（点击切换）",
        _ => "🌓 主题：跟随系统（点击切换）"
    };

    public bool HasTargetApp => !string.IsNullOrWhiteSpace(TargetAppName);
    public string TargetAppDisplay => HasTargetApp ? $"目标：{TargetAppName}" : string.Empty;
    public string VisibleCountSummary => $"显示 {Entries.Count} / {AllCount} 条";

    public bool IsEditingTextEntry => IsEditing && SelectedEntry?.IsText == true;
    public bool IsEditingLabelEntry => IsEditing && SelectedEntry is not null && !SelectedEntry.IsText;
    public string EditCharCountLabel
    {
        get
        {
            var lines = string.IsNullOrEmpty(EditBufferText) ? 0 : EditBufferText.Split('\n').Length;
            return $"{lines} 行 · {EditBufferText.Length} 字符";
        }
    }

    public bool IsEditValidJson => TryIsValidJson(EditBufferText);
    public string EditSyntaxStatus => IsEditValidJson ? "JSON 语法有效" : "纯文本编辑";
    public string EditModeHeader => SelectedEntry?.IsText == true ? "✏️ 编辑文本内容" : "✏️ 编辑条目备注";

    public event EventHandler<PasteActionRequestedEventArgs>? HideAndPasteRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? EditModeEntered;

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

    partial void OnIsPreviewOpenChanged(bool value)
    {
        if (!value && IsEditing)
        {
            IsEditing = false;
        }

        OnPropertyChanged(nameof(PreviewMenuHeader));
    }

    partial void OnIsEditingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsEditingTextEntry));
        OnPropertyChanged(nameof(IsEditingLabelEntry));
        OnPropertyChanged(nameof(EditModeHeader));
    }

    partial void OnEditBufferTextChanged(string value)
    {
        OnPropertyChanged(nameof(EditCharCountLabel));
        OnPropertyChanged(nameof(IsEditValidJson));
        OnPropertyChanged(nameof(EditSyntaxStatus));
    }

    partial void OnTargetAppNameChanged(string value)
    {
        OnPropertyChanged(nameof(HasTargetApp));
        OnPropertyChanged(nameof(TargetAppDisplay));
    }

    partial void OnSelectedEntryChanged(ClipboardEntryViewModel? value)
    {
        if (IsEditing)
        {
            IsEditing = false;
        }

        OnPropertyChanged(nameof(IsEditingTextEntry));
        OnPropertyChanged(nameof(IsEditingLabelEntry));
        OnPropertyChanged(nameof(EditModeHeader));
    }

    partial void OnIsCapturePausedChanged(bool value)
    {
        OnPropertyChanged(nameof(CaptureMenuHeader));
    }

    partial void OnAutoPasteOnSelectChanged(bool value)
    {
        OnPropertyChanged(nameof(AutoPasteMenuHeader));
    }

    partial void OnThemeModeChanged(AppThemeMode value)
    {
        OnPropertyChanged(nameof(ThemeMenuHeader));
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

    public async Task RefreshAsync(CancellationToken ct = default, bool preserveSelection = false, long? preferredSelectedId = null)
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

            var targetId = preferredSelectedId ?? (preserveSelection ? SelectedEntry?.Id : null);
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

            if (targetId.HasValue)
            {
                SelectedEntry = Entries.FirstOrDefault(e => e.Id == targetId.Value) ?? Entries.FirstOrDefault();
            }
            else
            {
                SelectedEntry = Entries.FirstOrDefault();
            }

            if (SelectedEntry is null)
            {
                IsPreviewOpen = false;
                IsEditing = false;
            }

            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(VisibleCountSummary));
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
            IsEditing = false;
            return;
        }

        IsPreviewOpen = !IsPreviewOpen;
    }

    [RelayCommand]
    private void BeginEdit(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null)
        {
            return;
        }

        if (SelectedEntry != target)
        {
            SelectedEntry = target;
        }

        EditBufferText = target.IsText ? target.FullText : target.PreviewText;
        IsPreviewOpen = true;
        IsEditing = true;
        EditModeEntered?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void CancelEdit()
    {
        IsEditing = false;
        EditBufferText = string.Empty;
    }

    [RelayCommand]
    private async Task SaveEditAsync()
    {
        await SaveEditCoreAsync(pasteAfterSave: false);
    }

    [RelayCommand]
    private async Task SaveAndPasteEditAsync()
    {
        await SaveEditCoreAsync(pasteAfterSave: true);
    }

    [RelayCommand]
    private void FormatJson()
    {
        if (!IsEditingTextEntry || string.IsNullOrWhiteSpace(EditBufferText))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(EditBufferText);
            EditBufferText = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            ShowTransientStatus("✨ 已格式化 JSON");
        }
        catch (JsonException)
        {
            ShowTransientStatus("⚠️ 当前内容不是有效 JSON");
        }
    }

    [RelayCommand]
    private void MinifyJson()
    {
        if (!IsEditingTextEntry || string.IsNullOrWhiteSpace(EditBufferText))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(EditBufferText);
            EditBufferText = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
            {
                WriteIndented = false,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            ShowTransientStatus("✨ 已压缩为单行 JSON");
        }
        catch (JsonException)
        {
            EditBufferText = string.Join(" ", EditBufferText
                .Replace("\r\n", "\n")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim()));
            ShowTransientStatus("✨ 已合并为单行文本");
        }
    }

    [RelayCommand]
    private void TrimEditText()
    {
        if (!IsEditing || string.IsNullOrEmpty(EditBufferText))
        {
            return;
        }

        EditBufferText = EditBufferText.Trim();
        ShowTransientStatus("✨ 已去除首尾空白");
    }

    private static bool TryIsValidJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (!(trimmed.StartsWith('{') && trimmed.EndsWith('}')) &&
            !(trimmed.StartsWith('[') && trimmed.EndsWith(']')))
        {
            return false;
        }

        try
        {
            using var _ = JsonDocument.Parse(trimmed);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task SaveEditCoreAsync(bool pasteAfterSave)
    {
        var target = SelectedEntry;
        if (!IsEditing || target is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(EditBufferText))
        {
            ShowTransientStatus("⚠️ 内容不能为空");
            return;
        }

        var updated = await _historyService.UpdateEntryContentAsync(target.Id, EditBufferText);
        if (updated is null)
        {
            ShowTransientStatus("⚠️ 保存修改失败");
            return;
        }

        IsEditing = false;
        await RefreshAsync(preferredSelectedId: updated.Id);
        ShowTransientStatus("💾 已保存修改");

        if (pasteAfterSave)
        {
            var refreshed = Entries.FirstOrDefault(e => e.Id == updated.Id);
            if (refreshed is not null)
            {
                await ActivateEntryAsync(refreshed, allowAutoPaste: true);
            }
        }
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

    [RelayCommand]
    private async Task ToggleAutoPasteAsync()
    {
        var next = !AutoPasteOnSelect;
        var updated = _historyService.CurrentSettings with { AutoPasteOnSelect = next };
        await _historyService.UpdateSettingsAsync(updated);
        ShowTransientStatus(next ? "⚡ 已开启自动粘贴" : "📋 已切换为仅复制模式");
    }

    [RelayCommand]
    private async Task CycleThemeAsync()
    {
        var nextTheme = ThemeMode switch
        {
            AppThemeMode.System => AppThemeMode.Dark,
            AppThemeMode.Dark => AppThemeMode.Light,
            _ => AppThemeMode.System
        };

        var updated = _historyService.CurrentSettings with { ThemeMode = nextTheme };
        await _historyService.UpdateSettingsAsync(updated);
        var label = nextTheme switch
        {
            AppThemeMode.Dark => "🌙 已切换为深色模式",
            AppThemeMode.Light => "☀️ 已切换为浅色模式",
            _ => "🌓 已切换为跟随系统主题"
        };
        ShowTransientStatus(label);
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
        AutoPasteOnSelect = settings.AutoPasteOnSelect;
        ThemeMode = settings.ThemeMode;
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
