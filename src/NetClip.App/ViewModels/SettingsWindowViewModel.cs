using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.App.ViewModels;

public sealed partial class SettingsWindowViewModel : ObservableObject
{
    private readonly IClipboardHistoryService _historyService;
    private readonly IGlobalHotkeyService _hotkeyService;

    public IReadOnlyList<string> AvailableKeys { get; } = new[]
    {
        "V", "C", "B", "H", "K", "M", "Q", "W", "Space", "Insert", "F1", "F2", "F3", "F4", "F6", "F8", "F9", "F10"
    };

    public IReadOnlyList<string> ThemeOptions { get; } = new[] { "跟随系统", "深色模式", "浅色模式" };

    [ObservableProperty] private bool _useAlt;
    [ObservableProperty] private bool _useCtrl;
    [ObservableProperty] private bool _useShift;
    [ObservableProperty] private bool _useWin;
    [ObservableProperty] private string _selectedKey = "V";
    [ObservableProperty] private int _maxHistoryItems = 500;
    [ObservableProperty] private bool _autoPasteOnSelect = true;
    [ObservableProperty] private bool _captureEnabled = true;
    [ObservableProperty] private int _selectedThemeIndex;
    [ObservableProperty] private string _ignoredAppsText = string.Empty;
    [ObservableProperty] private string _feedbackMessage = string.Empty;
    [ObservableProperty] private bool _isErrorFeedback;

    public string DataDirectoryPath { get; }

    public string HotkeyPreview
    {
        get
        {
            var parts = new List<string>(5);
            if (UseCtrl) parts.Add("Ctrl");
            if (UseAlt) parts.Add("Alt");
            if (UseShift) parts.Add("Shift");
            if (UseWin) parts.Add("Win");
            if (!string.IsNullOrWhiteSpace(SelectedKey)) parts.Add(SelectedKey.ToUpperInvariant());
            return parts.Count > 0 ? string.Join(" + ", parts) : "未设置";
        }
    }

    public event EventHandler? CloseRequested;

    partial void OnUseAltChanged(bool value) => OnPropertyChanged(nameof(HotkeyPreview));
    partial void OnUseCtrlChanged(bool value) => OnPropertyChanged(nameof(HotkeyPreview));
    partial void OnUseShiftChanged(bool value) => OnPropertyChanged(nameof(HotkeyPreview));
    partial void OnUseWinChanged(bool value) => OnPropertyChanged(nameof(HotkeyPreview));
    partial void OnSelectedKeyChanged(string value) => OnPropertyChanged(nameof(HotkeyPreview));

    public SettingsWindowViewModel(
        IClipboardHistoryService historyService,
        IGlobalHotkeyService hotkeyService,
        string dataDirectoryPath)
    {
        _historyService = historyService;
        _hotkeyService = hotkeyService;
        DataDirectoryPath = dataDirectoryPath;

        LoadFromSettings(_historyService.CurrentSettings);
    }

    private void LoadFromSettings(AppSettings s)
    {
        UseAlt = s.HotkeyModifiers.HasFlag(HotkeyModifiers.Alt);
        UseCtrl = s.HotkeyModifiers.HasFlag(HotkeyModifiers.Control);
        UseShift = s.HotkeyModifiers.HasFlag(HotkeyModifiers.Shift);
        UseWin = s.HotkeyModifiers.HasFlag(HotkeyModifiers.Win);
        SelectedKey = AvailableKeys.Contains(s.HotkeyKey, StringComparer.OrdinalIgnoreCase)
            ? AvailableKeys.First(k => string.Equals(k, s.HotkeyKey, StringComparison.OrdinalIgnoreCase))
            : "V";
        MaxHistoryItems = s.MaxHistoryItems;
        AutoPasteOnSelect = s.AutoPasteOnSelect;
        CaptureEnabled = s.CaptureEnabled;
        SelectedThemeIndex = (int)s.ThemeMode;
        IgnoredAppsText = string.Join(Environment.NewLine, s.IgnoredApps);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var modifiers = HotkeyModifiers.None;
        if (UseAlt) modifiers |= HotkeyModifiers.Alt;
        if (UseCtrl) modifiers |= HotkeyModifiers.Control;
        if (UseShift) modifiers |= HotkeyModifiers.Shift;
        if (UseWin) modifiers |= HotkeyModifiers.Win;

        if (modifiers == HotkeyModifiers.None)
        {
            FeedbackMessage = "请至少选择一个快捷键修饰键（Alt / Ctrl / Shift / Win）。";
            IsErrorFeedback = true;
            return;
        }

        var prev = _historyService.CurrentSettings;
        var regResult = _hotkeyService.Register(modifiers, SelectedKey);
        if (!regResult.Success && OperatingSystem.IsWindows())
        {
            // Restore previous working hotkey if the new one is taken
            _hotkeyService.Register(prev.HotkeyModifiers, prev.HotkeyKey);
            FeedbackMessage = regResult.ErrorMessage ?? "热键注册失败。";
            IsErrorFeedback = true;
            return;
        }

        var ignored = IgnoredAppsText
            .Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var updated = new AppSettings
        {
            MaxHistoryItems = Math.Clamp(MaxHistoryItems, 20, 10000),
            HotkeyModifiers = modifiers,
            HotkeyKey = SelectedKey,
            AutoPasteOnSelect = AutoPasteOnSelect,
            CaptureEnabled = CaptureEnabled,
            ThemeMode = (AppThemeMode)Math.Clamp(SelectedThemeIndex, 0, 2),
            IgnoredApps = ignored
        };

        await _historyService.UpdateSettingsAsync(updated);
        IsErrorFeedback = false;
        FeedbackMessage = $"已保存设置（当前呼出热键：{updated.FormatHotkeyDisplay()}）";
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task ClearUnpinnedHistoryAsync()
    {
        var count = await _historyService.ClearUnpinnedAsync();
        IsErrorFeedback = false;
        FeedbackMessage = count > 0 ? $"🧹 已清空 {count} 条未置顶历史记录" : "✨ 当前没有可清空的未置顶记录";
    }

    [RelayCommand]
    private void Cancel()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
