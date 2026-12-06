using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Localization;
using NetClip.Core.Localization;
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
        ? Loc.F(
            LKeys.Settings_Privacy_IgnoredSummary,
            IgnoredApps.Count,
            string.Join(Loc.T(LKeys.Settings_Status_ConflictSeparator), IgnoredApps.Take(3)),
            IgnoredApps.Count > 3 ? Loc.T(LKeys.Settings_Privacy_SummaryMoreSuffix) : string.Empty)
        : Loc.T(LKeys.Settings_Privacy_IgnoredSummaryEmpty);

    public ObservableCollection<AppPasteRuleViewModel> CustomPasteRules { get; } = new();
    [ObservableProperty] private string _newPasteRuleProcessName = string.Empty;
    [ObservableProperty] private int _selectedPasteRuleShortcutIndex = (int)PasteShortcutStyle.ShiftInsert;

    public bool HasCustomPasteRules => CustomPasteRules.Count > 0;

    public IReadOnlyList<LocalizedOption> PasteShortcutStyleOptions { get; } =
    [
        new(LKeys.Settings_Privacy_PasteStyleStandard),
        new(LKeys.Settings_Privacy_PasteStyleShiftInsert),
        new(LKeys.Settings_Privacy_PasteStyleCtrlShiftV)
    ];

    public string CustomPasteRulesSummaryText => CustomPasteRules.Count > 0
        ? Loc.F(
            LKeys.Settings_Privacy_CustomPasteSummary,
            CustomPasteRules.Count,
            string.Join(Loc.T(LKeys.Settings_Status_ConflictSeparator), CustomPasteRules.Take(3).Select(r => r.ProcessName)),
            CustomPasteRules.Count > 3 ? Loc.T(LKeys.Settings_Privacy_SummaryMoreSuffix) : string.Empty)
        : Loc.T(LKeys.Settings_Privacy_CustomPasteSummaryEmpty);

    // --- Tab 3: URL Preview & Network Privacy ---
    public IReadOnlyList<LocalizedOption> UrlPreviewFetchModeOptions { get; } =
    [
        new(LKeys.Settings_Privacy_FetchModeOnSelect),
        new(LKeys.Settings_Privacy_FetchModeManual),
        new(LKeys.Settings_Privacy_FetchModeDisabled)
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
        ? Loc.F(LKeys.Settings_Privacy_IgnoredDomainsSummary, UrlPreviewIgnoredDomains.Count)
        : Loc.T(LKeys.Settings_Privacy_IgnoredDomainsEmpty);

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
            SetStatus(Loc.F(LKeys.Settings_Privacy_IgnoredAppExists, clean), SettingsStatusSeverity.Info);
            NewIgnoredAppText = string.Empty;
            return;
        }

        IgnoredApps.Add(clean);
        OnPropertyChanged(nameof(HasIgnoredApps));
        OnPropertyChanged(nameof(IgnoredAppsSummaryText));
        SetStatus(Loc.F(LKeys.Settings_Privacy_IgnoredAppAdded, clean), SettingsStatusSeverity.Success);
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
            SetStatus(Loc.F(LKeys.Settings_Privacy_IgnoredAppRemoved, appName), SettingsStatusSeverity.Info);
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
                ? Loc.F(LKeys.Settings_Privacy_RestoredIgnoredAdded, added)
                : Loc.T(LKeys.Settings_Privacy_RestoredIgnoredAllPresent),
            added > 0 ? SettingsStatusSeverity.Success : SettingsStatusSeverity.Info);
    }

    [RelayCommand]
    private void AddCustomPasteRule()
    {
        var normalizedKey = ProcessNameNormalizer.NormalizeKey(NewPasteRuleProcessName);
        if (string.IsNullOrWhiteSpace(normalizedKey))
        {
            SetStatus(Loc.T(LKeys.Settings_Privacy_PasteRuleProcessRequired), SettingsStatusSeverity.Warning);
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
                ? Loc.F(LKeys.Settings_Privacy_PasteRuleUpdated, normalizedKey, AppPasteRuleViewModel.FormatShortcut(style))
                : Loc.F(LKeys.Settings_Privacy_PasteRuleAdded, normalizedKey, AppPasteRuleViewModel.FormatShortcut(style)),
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
            SetStatus(Loc.F(LKeys.Settings_Privacy_PasteRuleRemoved, rule.ProcessName), SettingsStatusSeverity.Info);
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
                ? Loc.F(LKeys.Settings_Privacy_RestoredPasteRulesAdded, added)
                : Loc.T(LKeys.Settings_Privacy_RestoredPasteRulesAllPresent),
            added > 0 ? SettingsStatusSeverity.Success : SettingsStatusSeverity.Info);
    }

    [RelayCommand]
    private void AddIgnoredPreviewDomain()
    {
        var normalized = AppSettingsSanitizer.NormalizeIgnoredPreviewDomain(NewIgnoredPreviewDomainText);
        if (string.IsNullOrEmpty(normalized))
        {
            SetStatus(Loc.T(LKeys.Settings_Privacy_DomainInvalid), SettingsStatusSeverity.Warning);
            return;
        }

        if (UrlPreviewIgnoredDomains.Any(d => string.Equals(d, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            SetStatus(Loc.F(LKeys.Settings_Privacy_DomainExists, normalized), SettingsStatusSeverity.Info);
            NewIgnoredPreviewDomainText = string.Empty;
            return;
        }

        UrlPreviewIgnoredDomains.Add(normalized);
        NewIgnoredPreviewDomainText = string.Empty;
        SetStatus(Loc.F(LKeys.Settings_Privacy_DomainAdded, normalized), SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private void RemoveIgnoredPreviewDomain(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain)) return;
        if (UrlPreviewIgnoredDomains.Remove(domain))
        {
            SetStatus(Loc.F(LKeys.Settings_Privacy_DomainRemoved, domain), SettingsStatusSeverity.Info);
        }
    }
}
