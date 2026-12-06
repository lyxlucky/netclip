using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.ViewModels;

public sealed partial class SettingsViewModel
{
    // --- Tab 3: Privacy, Ignored Apps, Simulated Paste & URL Policy ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoPasteSubOptionsOpacity))]
    private bool _autoPasteOnSelect = true;

    public double AutoPasteSubOptionsOpacity => AutoPasteOnSelect ? 1.0 : 0.55;

    [ObservableProperty] private bool _pasteAsPlainTextByDefault;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasteDelayMsInput))]
    private int _pasteDelayMs = 70;

    public decimal? PasteDelayMsInput
    {
        get => PasteDelayMs;
        set { if (value.HasValue) PasteDelayMs = Math.Clamp((int)Math.Round(value.Value), 0, 1000); }
    }

    public ObservableCollection<string> IgnoredApps { get; } = new();
    public ObservableCollection<string> RecentSourceApps { get; } = new();
    [ObservableProperty] private string _newIgnoredAppText = string.Empty;

    public bool HasIgnoredApps => IgnoredApps.Count > 0;
    public bool HasRecentSourceApps => RecentSourceApps.Count > 0;

    public string IgnoredAppsSummaryText => IgnoredApps.Count > 0
        ? $"已屏蔽 {IgnoredApps.Count} 个敏感进程（{string.Join("、", IgnoredApps.Take(3))}{(IgnoredApps.Count > 3 ? " 等" : string.Empty)}）"
        : "当前未配置自定义忽略进程（仍受 Windows 隐私剪贴板格式保护）";

    public ObservableCollection<AppPasteRuleViewModel> CustomPasteRules { get; } = new();
    [ObservableProperty] private string _newPasteRuleProcessName = string.Empty;
    [ObservableProperty] private int _selectedPasteRuleShortcutIndex = (int)PasteShortcutStyle.ShiftInsert;

    public bool HasCustomPasteRules => CustomPasteRules.Count > 0;

    public IReadOnlyList<string> PasteShortcutStyleOptions { get; } =
    [
        "Ctrl + V（标准粘贴）",
        "Shift + Insert（终端推荐）",
        "Ctrl + Shift + V（Windows Terminal）"
    ];

    public string CustomPasteRulesSummaryText => CustomPasteRules.Count > 0
        ? $"已配置 {CustomPasteRules.Count} 条应用专属粘贴快捷键（{string.Join("、", CustomPasteRules.Take(3).Select(r => r.ProcessName))}{(CustomPasteRules.Count > 3 ? " 等" : string.Empty)}）"
        : "全部应用均使用默认 Ctrl+V 模拟粘贴";

    // --- Tab 3: URL Preview & Network Privacy ---
    public IReadOnlyList<string> UrlPreviewFetchModeOptions { get; } =
    [
        "选中条目时按需加载（推荐）",
        "仅手动点击加载",
        "完全禁用（离线模式）"
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUrlRemotePreviewEnabled))]
    [NotifyPropertyChangedFor(nameof(IsUrlPreviewDisabled))]
    [NotifyPropertyChangedFor(nameof(UrlPreviewSubOptionsOpacity))]
    private int _selectedUrlPreviewFetchModeIndex = (int)UrlPreviewFetchMode.OnSelect;

    public bool IsUrlRemotePreviewEnabled => SelectedUrlPreviewFetchModeIndex != (int)UrlPreviewFetchMode.Disabled;
    public bool IsUrlPreviewDisabled => !IsUrlRemotePreviewEnabled;
    public double UrlPreviewSubOptionsOpacity => IsUrlRemotePreviewEnabled ? 1.0 : 0.55;

    [ObservableProperty] private bool _urlPreviewSkipSensitiveUrls = true;
    [ObservableProperty] private bool _urlPreviewBlockPrivateNetworks = true;
    [ObservableProperty] private bool _urlPreviewLoadImages = true;
    public ObservableCollection<string> UrlPreviewIgnoredDomains { get; } = new();
    [ObservableProperty] private string _newIgnoredPreviewDomainText = string.Empty;
    public bool HasUrlPreviewIgnoredDomains => UrlPreviewIgnoredDomains.Count > 0;
    public string UrlPreviewIgnoredDomainsSummaryText => UrlPreviewIgnoredDomains.Count > 0
        ? $"已忽略 {UrlPreviewIgnoredDomains.Count} 条预览域名规则"
        : "未添加自定义忽略预览域名（可添加如 *.corp.local、mail.google.com）";

    private async Task RefreshRecentSourceAppsAsync()
    {
        try
        {
            var topApps = await _historyService.GetTopSourceAppsAsync(10);
            RecentSourceApps.Clear();
            foreach (var app in topApps)
            {
                var clean = app?.Trim();
                if (!string.IsNullOrWhiteSpace(clean) &&
                    !RecentSourceApps.Any(x => ProcessNameNormalizer.AreEquivalent(x, clean)))
                {
                    RecentSourceApps.Add(clean);
                }
            }
        }
        catch
        {
            // Keep existing suggestions on transient query failure
        }

        OnPropertyChanged(nameof(HasRecentSourceApps));
    }

    [RelayCommand]
    private void AddIgnoredApp()
    {
        var clean = NewIgnoredAppText?.Trim();
        if (string.IsNullOrWhiteSpace(clean))
        {
            return;
        }

        if (IgnoredApps.Any(a => ProcessNameNormalizer.AreEquivalent(a, clean)))
        {
            SetStatus($"进程「{clean}」已在忽略名单中（不区分大小写及 .exe 后缀）。", SettingsStatusSeverity.Info);
            NewIgnoredAppText = string.Empty;
            return;
        }

        IgnoredApps.Add(clean);
        OnPropertyChanged(nameof(HasIgnoredApps));
        OnPropertyChanged(nameof(IgnoredAppsSummaryText));
        SetStatus($"已添加忽略进程「{clean}」，点击「应用」或「保存并关闭」生效。", SettingsStatusSeverity.Success);
        NewIgnoredAppText = string.Empty;
    }

    [RelayCommand]
    private void QuickAddIgnoredApp(string? appName)
    {
        if (string.IsNullOrWhiteSpace(appName)) return;
        NewIgnoredAppText = appName.Trim();
        AddIgnoredApp();
    }

    [RelayCommand]
    private void RemoveIgnoredApp(string appName)
    {
        if (IgnoredApps.Remove(appName))
        {
            OnPropertyChanged(nameof(HasIgnoredApps));
            OnPropertyChanged(nameof(IgnoredAppsSummaryText));
            SetStatus($"已移除忽略进程「{appName}」。", SettingsStatusSeverity.Info);
        }
    }

    [RelayCommand]
    private void RestoreDefaultIgnoredApps()
    {
        var added = 0;
        foreach (var def in AppSettings.DefaultIgnoredApps)
        {
            if (!IgnoredApps.Any(a => ProcessNameNormalizer.AreEquivalent(a, def)))
            {
                IgnoredApps.Add(def);
                added++;
            }
        }

        OnPropertyChanged(nameof(HasIgnoredApps));
        OnPropertyChanged(nameof(IgnoredAppsSummaryText));
        SetStatus(
            added > 0
                ? $"已补充 {added} 项推荐敏感进程（1Password / KeePassXC / Bitwarden），点击「应用」或「保存并关闭」生效。"
                : "全部推荐密码管理器已在忽略名单中。",
            added > 0 ? SettingsStatusSeverity.Success : SettingsStatusSeverity.Info);
    }

    [RelayCommand]
    private void AddCustomPasteRule()
    {
        var normalizedKey = ProcessNameNormalizer.NormalizeKey(NewPasteRuleProcessName);
        if (string.IsNullOrWhiteSpace(normalizedKey))
        {
            SetStatus("请输入目标应用进程名（如 alacritty 或 WindowsTerminal）。", SettingsStatusSeverity.Warning);
            return;
        }

        var style = (PasteShortcutStyle)Math.Clamp(SelectedPasteRuleShortcutIndex, 0, PasteShortcutStyleOptions.Count - 1);
        var existing = CustomPasteRules.FirstOrDefault(r =>
            ProcessNameNormalizer.AreEquivalent(r.ProcessName, normalizedKey));
        var wasUpdated = existing is not null;
        if (existing is not null)
        {
            CustomPasteRules.Remove(existing);
        }

        CustomPasteRules.Add(new AppPasteRuleViewModel(new AppPasteRule(normalizedKey, style)));
        NewPasteRuleProcessName = string.Empty;
        OnPropertyChanged(nameof(HasCustomPasteRules));
        OnPropertyChanged(nameof(CustomPasteRulesSummaryText));
        SetStatus(
            wasUpdated
                ? $"已更新粘贴规则：{normalizedKey} → {AppPasteRuleViewModel.FormatShortcut(style)}（点击「应用」或「保存并关闭」生效）。"
                : $"已添加粘贴规则：{normalizedKey} → {AppPasteRuleViewModel.FormatShortcut(style)}（点击「应用」或「保存并关闭」生效）。",
            SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private void QuickAddCustomPasteRule(string? appName)
    {
        if (string.IsNullOrWhiteSpace(appName)) return;
        NewPasteRuleProcessName = appName.Trim();
        AddCustomPasteRule();
    }

    [RelayCommand]
    private void RemoveCustomPasteRule(AppPasteRuleViewModel? rule)
    {
        if (rule is not null && CustomPasteRules.Remove(rule))
        {
            OnPropertyChanged(nameof(HasCustomPasteRules));
            OnPropertyChanged(nameof(CustomPasteRulesSummaryText));
            SetStatus($"已移除 {rule.ProcessName} 的专属粘贴规则。", SettingsStatusSeverity.Info);
        }
    }

    [RelayCommand]
    private void RestoreDefaultCustomPasteRules()
    {
        var added = 0;
        foreach (var def in AppSettings.DefaultCustomPasteRules)
        {
            if (!CustomPasteRules.Any(r => ProcessNameNormalizer.AreEquivalent(r.ProcessName, def.ProcessName)))
            {
                CustomPasteRules.Add(new AppPasteRuleViewModel(def));
                added++;
            }
        }

        OnPropertyChanged(nameof(HasCustomPasteRules));
        OnPropertyChanged(nameof(CustomPasteRulesSummaryText));
        SetStatus(
            added > 0
                ? $"已恢复 {added} 条推荐终端粘贴规则（WindowsTerminal / PuTTY / mintty / xshell），点击「应用」或「保存并关闭」生效。"
                : "全部推荐终端粘贴规则均已配置。",
            added > 0 ? SettingsStatusSeverity.Success : SettingsStatusSeverity.Info);
    }

    [RelayCommand]
    private void AddIgnoredPreviewDomain()
    {
        var normalized = AppSettingsSanitizer.NormalizeIgnoredPreviewDomain(NewIgnoredPreviewDomainText);
        if (string.IsNullOrEmpty(normalized))
        {
            SetStatus("无效的域名规则（示例：mail.google.com 或 *.corp.local）。", SettingsStatusSeverity.Warning);
            return;
        }

        if (UrlPreviewIgnoredDomains.Any(d => string.Equals(d, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            SetStatus($"域名规则「{normalized}」已在黑名单中。", SettingsStatusSeverity.Info);
            NewIgnoredPreviewDomainText = string.Empty;
            return;
        }

        UrlPreviewIgnoredDomains.Add(normalized);
        NewIgnoredPreviewDomainText = string.Empty;
        SetStatus($"已添加预览忽略域名「{normalized}」，点击「应用」或「保存并关闭」生效。", SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private void RemoveIgnoredPreviewDomain(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain)) return;
        if (UrlPreviewIgnoredDomains.Remove(domain))
        {
            SetStatus($"已移除预览忽略域名「{domain}」。", SettingsStatusSeverity.Info);
        }
    }
}
