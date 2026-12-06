using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NetClip.App.Controls;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.App.Views.Settings;
using NetClip.Core.Localization;

namespace NetClip.App.Views;

public partial class SettingsWindow : Window
{
    private readonly Dictionary<string, Control> _tabViewCache = new(StringComparer.Ordinal);
    private SettingsViewModel? _boundViewModel;
    private DispatcherTimer? _statusAutoDismissTimer;
    private Border? _highlightedCard;
    private DispatcherTimer? _highlightTimer;
    private string? _pendingInitialAnchorKey;

    public int InstantiatedTabCount => _tabViewCache.Count;

    public bool IsTabInstantiated(string tabKey) => _tabViewCache.ContainsKey(tabKey);

    public SettingsWindow()
    {
        InitializeComponent();
        BorderlessWindowResizeHelper.Attach(this);
        AddHandler(KeyDownEvent, OnSettingsKeyDownTunnel, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnSettingsKeyDownBubble, RoutingStrategies.Bubble);
        AddHandler(LostFocusEvent, OnControlLostFocusBubble, RoutingStrategies.Bubble);
        AddHandler(PointerReleasedEvent, OnSettingToggleRowPointerReleased, RoutingStrategies.Bubble);
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty)
            {
                SyncMaximizedChrome();
            }
        };
    }

    public static bool ShouldHandleEscapeToClose(
        bool isRecordingHotkey,
        bool hasOpenComboBoxDropDown,
        bool alreadyHandled)
    {
        return !isRecordingHotkey && !hasOpenComboBoxDropDown && !alreadyHandled;
    }

    public static (string TabKey, string? AnchorKey) ParseNavigationTarget(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return ("general", null);
        }

        var trimmed = target.Trim();
        var sepIdx = trimmed.IndexOf(':');
        if (sepIdx < 0)
        {
            return (trimmed, null);
        }

        var tab = trimmed[..sepIdx].Trim();
        var anchor = trimmed[(sepIdx + 1)..].Trim();
        return (
            string.IsNullOrEmpty(tab) ? "general" : tab,
            string.IsNullOrEmpty(anchor) ? null : anchor);
    }

    public SettingsWindow(SettingsViewModel vm, string? initialAnchorKey = null) : this()
    {
        _boundViewModel = vm;
        _pendingInitialAnchorKey = string.IsNullOrWhiteSpace(initialAnchorKey) ? null : initialAnchorKey.Trim();
        DataContext = vm;
        Icon = AppIconFactory.CreateWindowIcon();
        EnsureActiveTabContent(vm.ActiveTab);
        vm.RequestClose += OnViewModelRequestClose;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        vm.ScrollToAnchorRequested += OnScrollToAnchorRequested;
        Opened += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_pendingInitialAnchorKey))
            {
                var anchorToScroll = _pendingInitialAnchorKey;
                _pendingInitialAnchorKey = null;
                OnScrollToAnchorRequested(this, anchorToScroll);
            }

            // Defer live DB/network/registry metric refresh until after the initial layout & GPU frame commit
            // so opening SettingsWindow never stalls first-frame presentation.
            Dispatcher.UIThread.Post(async () =>
            {
                if (!IsVisible)
                {
                    return;
                }

                try
                {
                    await vm.RefreshDynamicMetricsAsync();
                }
                catch (Exception ex)
                {
                    vm.SetStatus(Loc.F(LKeys.Settings_Status_LoadMetricsFailed, ex.Message), SettingsStatusSeverity.Error);
                }
            }, DispatcherPriority.Background);
        };
    }

    /// <summary>
    /// Lazily instantiates and caches each of the 6 independent tab UserControls on first visit.
    /// </summary>
    public void EnsureActiveTabContent(string? tabKey)
    {
        var normalized = string.IsNullOrWhiteSpace(tabKey) ? "general" : tabKey;
        var activeVm = _boundViewModel ?? DataContext;
        if (!_tabViewCache.TryGetValue(normalized, out var view))
        {
            view = CreateTabView(normalized);
            if (activeVm is not null)
            {
                view.DataContext = activeVm;
            }

            _tabViewCache[normalized] = view;
        }
        else if (activeVm is not null && !ReferenceEquals(view.DataContext, activeVm))
        {
            view.DataContext = activeVm;
        }

        if (!ReferenceEquals(ActiveTabHost.Content, view))
        {
            ActiveTabHost.Content = view;
        }
    }

    private static Control CreateTabView(string tabKey) => tabKey switch
    {
        "hotkeys" => new SettingsHotkeysTabView(),
        "privacy" => new SettingsPrivacyTabView(),
        "lan" => new SettingsLanSyncTabView(),
        "appearance" => new SettingsAppearanceTabView(),
        "storage" => new SettingsStorageTabView(),
        "ocr" => new SettingsOcrTabView(),
        _ => new SettingsGeneralTabView()
    };

    private void OnViewModelRequestClose(object? sender, EventArgs e) => Close();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.ActiveTab) && _boundViewModel is not null)
        {
            EnsureActiveTabContent(_boundViewModel.ActiveTab);
            ResetContentScroll();
        }
        else if (e.PropertyName is nameof(SettingsViewModel.StatusBannerText) or nameof(SettingsViewModel.StatusSeverity))
        {
            ScheduleStatusAutoDismissIfNeeded();
        }
    }

    private void ScheduleStatusAutoDismissIfNeeded()
    {
        _statusAutoDismissTimer?.Stop();
        if (_boundViewModel is null || !_boundViewModel.HasStatusBanner)
        {
            return;
        }

        if (_boundViewModel.StatusSeverity is not (SettingsStatusSeverity.Info or SettingsStatusSeverity.Success))
        {
            return;
        }

        _statusAutoDismissTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _statusAutoDismissTimer.Tick -= OnStatusAutoDismissTick;
        _statusAutoDismissTimer.Tick += OnStatusAutoDismissTick;
        _statusAutoDismissTimer.Start();
    }

    private void OnStatusAutoDismissTick(object? sender, EventArgs e)
    {
        _statusAutoDismissTimer?.Stop();
        if (_boundViewModel is not null &&
            _boundViewModel.StatusSeverity is SettingsStatusSeverity.Info or SettingsStatusSeverity.Success)
        {
            _boundViewModel.DismissStatusBannerCommand.Execute(null);
        }
    }

    private void OnScrollToAnchorRequested(object? sender, string anchorKey)
    {
        if (string.IsNullOrWhiteSpace(anchorKey))
        {
            return;
        }

        if (_boundViewModel is not null)
        {
            EnsureActiveTabContent(_boundViewModel.ActiveTab);
        }

        Dispatcher.UIThread.Post(() =>
        {
            var target = this.GetVisualDescendants()
                .OfType<Border>()
                .FirstOrDefault(b => b.IsEffectivelyVisible && string.Equals(b.Tag as string, anchorKey, StringComparison.Ordinal));
            if (target is null)
            {
                return;
            }

            target.BringIntoView();
            HighlightSectionCard(target);
        }, DispatcherPriority.Loaded);
    }

    private void HighlightSectionCard(Border card)
    {
        _highlightTimer?.Stop();
        _highlightedCard?.Classes.Remove("search-highlight");
        _highlightedCard = card;
        card.Classes.Add("search-highlight");

        _highlightTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        _highlightTimer.Tick -= OnHighlightTimerTick;
        _highlightTimer.Tick += OnHighlightTimerTick;
        _highlightTimer.Start();
    }

    private void OnHighlightTimerTick(object? sender, EventArgs e)
    {
        _highlightTimer?.Stop();
        _highlightedCard?.Classes.Remove("search-highlight");
        _highlightedCard = null;
    }

    /// <summary>
    /// Enables full-row click toggling on all SettingToggleRow borders ([SET-P2-1])
    /// without interfering with direct clicks on buttons, inputs, or the ToggleSwitch itself.
    /// </summary>
    private void OnSettingToggleRowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Handled || e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        if (e.Source is not Visual sourceVisual)
        {
            return;
        }

        if (sourceVisual is ToggleSwitch or Button or TextBox or ComboBox or NumericUpDown or Slider or CheckBox ||
            sourceVisual.FindAncestorOfType<ToggleSwitch>() is not null ||
            sourceVisual.FindAncestorOfType<Button>() is not null ||
            sourceVisual.FindAncestorOfType<TextBox>() is not null ||
            sourceVisual.FindAncestorOfType<ComboBox>() is not null ||
            sourceVisual.FindAncestorOfType<NumericUpDown>() is not null ||
            sourceVisual.FindAncestorOfType<Slider>() is not null ||
            sourceVisual.FindAncestorOfType<CheckBox>() is not null)
        {
            return;
        }

        var toggleRow = sourceVisual as Border;
        while (toggleRow is not null && !toggleRow.Classes.Contains("SettingToggleRow"))
        {
            toggleRow = toggleRow.FindAncestorOfType<Border>();
        }

        toggleRow ??= sourceVisual.GetVisualAncestors()
            .OfType<Border>()
            .FirstOrDefault(b => b.Classes.Contains("SettingToggleRow"));

        if (toggleRow is null || !toggleRow.IsEffectivelyEnabled)
        {
            return;
        }

        var toggle = toggleRow.GetVisualDescendants()
            .OfType<ToggleSwitch>()
            .FirstOrDefault(t => t.IsEffectivelyVisible && t.IsEffectivelyEnabled);
        if (toggle is null)
        {
            return;
        }

        toggle.IsChecked = !(toggle.IsChecked ?? false);
        e.Handled = true;
    }

    private void OnControlLostFocusBubble(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Visual v)
        {
            var nud = v as NumericUpDown ?? v.FindAncestorOfType<NumericUpDown>();
            if (nud is not null && !nud.Value.HasValue && _boundViewModel is not null)
            {
                // Snap emptied NumericUpDown back to its valid minimum/backing value cleanly
                nud.Value = nud.Tag switch
                {
                    "PasteDelayMs" => _boundViewModel.PasteDelayMs,
                    "LanSyncPort" => _boundViewModel.LanSyncPort,
                    "LanMaxAutoSyncSizeMB" => _boundViewModel.LanMaxAutoSyncSizeMB,
                    "MaxHistoryItems" => _boundViewModel.MaxHistoryItems,
                    "AutoExpireDays" => _boundViewModel.AutoExpireDays,
                    "MaxClipSizeMB" => _boundViewModel.MaxClipSizeMB,
                    "UrlPreviewCacheTtlDays" => _boundViewModel.UrlPreviewCacheTtlDays,
                    "UrlPreviewMaxCacheMB" => _boundViewModel.UrlPreviewMaxCacheMB,
                    "LogRetentionDays" => _boundViewModel.LogRetentionDays,
                    "OcrRequestTimeoutSeconds" => _boundViewModel.OcrRequestTimeoutSeconds,
                    _ => nud.Minimum
                };
            }
        }
    }

    private void OnSearchResultPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm &&
            sender is ListBox lb &&
            lb.SelectedItem is SettingsSearchEntry entry)
        {
            vm.JumpToSearchResultCommand.Execute(entry);
        }
    }

    public void ResetContentScroll()
    {
        ContentScrollViewer.Offset = Vector.Zero;
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.Source is Button || (e.Source as Visual)?.FindAncestorOfType<Button>() is not null)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMaximizeRestore();
            return;
        }

        BeginMoveDrag(e);
    }

    private void OnMaximizeRestoreClicked(object? sender, RoutedEventArgs e)
    {
        ToggleMaximizeRestore();
    }

    private void ToggleMaximizeRestore()
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void SyncMaximizedChrome()
    {
        var isMax = WindowState == WindowState.Maximized;
        SettingsShellBorder.CornerRadius = isMax ? new CornerRadius(0) : new CornerRadius(12);
        SettingsShellBorder.BorderThickness = isMax ? new Thickness(0) : new Thickness(1);
        var iconKey = isMax ? "IconFilterNone" : "IconCropSquare";
        if (this.TryFindResource(iconKey, ActualThemeVariant, out var res) && res is Geometry geo)
        {
            MaximizeButtonIcon.Data = geo;
        }
    }

    private void OnSettingsKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;

        // Interactive inline hotkey recording (Screen 20 / 21)
        if (!string.IsNullOrEmpty(vm.RecordingActionKey))
        {
            if (e.Key == Key.Escape)
            {
                vm.CancelRecordingHotkeyCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (HotkeyRecorderBox.IsModifierOnlyKey(e.Key))
            {
                e.Handled = true;
                return;
            }

            if (HotkeyRecorderBox.TryBuildGestureFromKey(e.Key, e.KeyModifiers, vm.IsRecordingInWindow, out var mods, out _, out var formatted))
            {
                if (mods.HasFlag(NetClip.Core.Models.HotkeyModifiers.Win) && !vm.IsRecordingInWindow && !vm.AllowWinKeyModifier)
                {
                    vm.SetStatus(Loc.T(LKeys.Settings_Status_WinKeyModifierDisabledHint), SettingsStatusSeverity.Warning);
                    e.Handled = true;
                    return;
                }

                vm.CommitRecordedHotkey(formatted);
                e.Handled = true;
                return;
            }

            vm.SetStatus(
                !vm.IsRecordingInWindow && e.KeyModifiers == KeyModifiers.None
                    ? Loc.T(LKeys.Settings_Status_GlobalHotkeyModifierHint)
                    : Loc.T(LKeys.Settings_Status_UnsupportedKeyHint),
                SettingsStatusSeverity.Warning);
            e.Handled = true;
            return;
        }

        // Keyboard navigation inside Ctrl+K cross-tab search results ([SET-P1-3])
        if ((SettingsSearchBox.IsKeyboardFocusWithin || vm.IsSearchingSettings) && vm.IsSearchingSettings)
        {
            if (e.Key == Key.Down)
            {
                vm.MoveSearchSelection(+1);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Up)
            {
                vm.MoveSearchSelection(-1);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter && vm.HasSettingsSearchResults)
            {
                vm.JumpToSelectedSearchResultCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.S)
        {
            vm.ApplyOnlyCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Ctrl+K / Ctrl+F focus cross-tab settings search
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.K or Key.F)
        {
            SettingsSearchBox.Focus();
            SettingsSearchBox.SelectAll();
            e.Handled = true;
            return;
        }

        // Ctrl+1..7 quick tab navigation
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is >= Key.D1 and <= Key.D7)
        {
            vm.SelectTabByIndex(e.Key - Key.D1);
            e.Handled = true;
            return;
        }

        // Ctrl+Tab / Ctrl+Shift+Tab cycle tabs
        if (e.Key == Key.Tab && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            vm.SelectRelativeTab(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            e.Handled = true;
            return;
        }

        // Up/Down arrow navigation inside left sidebar
        if (e.Key is Key.Up or Key.Down && NavSidebarPanel.IsKeyboardFocusWithin)
        {
            var navButtons = NavSidebarPanel.Children.OfType<Button>().ToList();
            var focusedIdx = navButtons.FindIndex(b => b.IsFocused);
            if (navButtons.Count > 0)
            {
                var nextIdx = focusedIdx < 0
                    ? 0
                    : (focusedIdx + (e.Key == Key.Down ? 1 : -1) + navButtons.Count) % navButtons.Count;
                navButtons[nextIdx].Focus();
                vm.SelectTabByIndex(nextIdx);
                e.Handled = true;
            }
        }
    }

    private void OnSettingsKeyDownBubble(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not SettingsViewModel vm)
        {
            return;
        }

        var hasOpenDropDown = this.GetVisualDescendants().OfType<ComboBox>().Any(c => c.IsDropDownOpen);
        if (!ShouldHandleEscapeToClose(!string.IsNullOrEmpty(vm.RecordingActionKey), hasOpenDropDown, e.Handled))
        {
            return;
        }

        // Layered Esc unwind: search > inline editor / confirmations > cancel/close window
        if (vm.TryDismissTopTransientOverlay())
        {
            e.Handled = true;
            return;
        }

        vm.CancelCommand.Execute(null);
        e.Handled = true;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        _statusAutoDismissTimer?.Stop();
        _highlightTimer?.Stop();
        if (_boundViewModel is not null)
        {
            _boundViewModel.RequestClose -= OnViewModelRequestClose;
            _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _boundViewModel.ScrollToAnchorRequested -= OnScrollToAnchorRequested;
            _boundViewModel.Dispose();
        }

        if (DataContext is SettingsViewModel vm)
        {
            vm.RevertLivePreviewIfUnsaved();
        }

        _tabViewCache.Clear();
        base.OnClosing(e);
    }

    public async Task TriggerExportNcbakPickerAsync()
    {
        if (DataContext is not SettingsViewModel vm) return;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Loc.T(LKeys.Settings_Picker_ExportNcbakTitle),
                SuggestedFileName = $"netclip_backup_{DateTime.Now:yyyyMMdd}.ncbak",
                DefaultExtension = "ncbak",
                FileTypeChoices = [new FilePickerFileType(Loc.T(LKeys.Settings_Picker_NcbakFilter)) { Patterns = ["*.ncbak", "*.zip"] }]
            });
            var path = file?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                await vm.ExportBackupNcbakAsync(path);
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<SettingsWindow>().ViewActionFailed(ex, nameof(SettingsWindow), "ExportBackupNcbak");
            vm.SetStatus(Loc.F(LKeys.Settings_Picker_ExportNcbakFailed, ex.Message), SettingsStatusSeverity.Error);
        }
    }

    public async Task TriggerRestoreNcbakPickerAsync()
    {
        if (DataContext is not SettingsViewModel vm) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T(LKeys.Settings_Picker_RestoreNcbakTitle),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(Loc.T(LKeys.Settings_Picker_RestoreFilter)) { Patterns = ["*.ncbak", "*.zip", "*.json"] }]
            });
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                await vm.RestoreBackupAsync(path);
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<SettingsWindow>().ViewActionFailed(ex, nameof(SettingsWindow), "RestoreBackup");
            vm.SetStatus(Loc.F(LKeys.Settings_Picker_RestoreFailed, ex.Message), SettingsStatusSeverity.Error);
        }
    }

    private async void OnExportConfigJsonClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Loc.T(LKeys.Settings_Picker_ExportConfigTitle),
                SuggestedFileName = "netclip_config.json",
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType(Loc.T(LKeys.Settings_Picker_ConfigFilter)) { Patterns = ["*.json"] }]
            });
            var path = file?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                await vm.ExportConfigJsonAsync(path);
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<SettingsWindow>().ViewActionFailed(ex, nameof(SettingsWindow), "ExportConfigJson");
            vm.SetStatus(Loc.F(LKeys.Settings_Picker_ExportConfigFailed, ex.Message), SettingsStatusSeverity.Error);
        }
    }

    private async void OnImportConfigJsonClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T(LKeys.Settings_Picker_ImportConfigTitle),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(Loc.T(LKeys.Settings_Picker_ConfigFilter)) { Patterns = ["*.json"] }]
            });
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                await vm.ImportConfigJsonAsync(path);
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<SettingsWindow>().ViewActionFailed(ex, nameof(SettingsWindow), "ImportConfigJson");
            vm.SetStatus(Loc.F(LKeys.Settings_Status_ConfigImportFailed, ex.Message), SettingsStatusSeverity.Error);
        }
    }

    private async Task<IStorageFolder?> TryGetSuggestedDatabaseFolderAsync(SettingsViewModel vm)
    {
        try
        {
            string? dir = null;
            if (NetClip.Infrastructure.Data.StoragePathResolver.TryResolveCustomDatabaseTarget(vm.DatabaseFilePath, out var target, out _) &&
                target is not null &&
                Directory.Exists(target.DataDirectory))
            {
                dir = target.DataDirectory;
            }

            if (!string.IsNullOrWhiteSpace(dir))
            {
                return await StorageProvider.TryGetFolderFromPathAsync(dir);
            }
        }
        catch
        {
        }

        return null;
    }

    public async Task TriggerBrowseDbFilePickerAsync()
    {
        if (DataContext is not SettingsViewModel vm || !vm.CanEditDatabasePath) return;
        try
        {
            var startFolder = await TryGetSuggestedDatabaseFolderAsync(vm);
            var suggestedFileName = "netclip.db";
            if (NetClip.Infrastructure.Data.StoragePathResolver.TryResolveCustomDatabaseTarget(vm.DatabaseFilePath, out var target, out _) &&
                target is not null)
            {
                var candidate = Path.GetFileName(target.DatabasePath);
                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    suggestedFileName = candidate;
                }
            }

            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Loc.T(LKeys.Settings_Picker_BrowseDbFileTitle),
                SuggestedFileName = suggestedFileName,
                DefaultExtension = "db",
                ShowOverwritePrompt = false,
                SuggestedStartLocation = startFolder,
                FileTypeChoices =
                [
                    new FilePickerFileType(Loc.T(LKeys.Settings_Picker_SqliteFilter)) { Patterns = ["*.db", "*.sqlite", "*.sqlite3", "*.db3"] }
                ]
            });
            var path = file?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                vm.SetCustomDatabasePathDraft(path);
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<SettingsWindow>().ViewActionFailed(ex, nameof(SettingsWindow), "BrowseCustomDatabaseFile");
            vm.SetStatus(Loc.F(LKeys.Settings_Picker_BrowseDbFileFailed, ex.Message), SettingsStatusSeverity.Error);
        }
    }

    public async Task TriggerBrowseDbFolderPickerAsync()
    {
        if (DataContext is not SettingsViewModel vm || !vm.CanEditDatabasePath) return;
        try
        {
            var startFolder = await TryGetSuggestedDatabaseFolderAsync(vm);
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Loc.T(LKeys.Settings_Picker_BrowseDbFolderTitle),
                AllowMultiple = false,
                SuggestedStartLocation = startFolder
            });
            var dir = folders.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(dir))
            {
                vm.SetCustomDatabasePathDraft(dir);
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<SettingsWindow>().ViewActionFailed(ex, nameof(SettingsWindow), "BrowseCustomDatabaseFolder");
            vm.SetStatus(Loc.F(LKeys.Settings_Picker_BrowseDbFolderFailed, ex.Message), SettingsStatusSeverity.Error);
        }
    }

    public async Task TriggerMigrateDbPathPickerAsync()
    {
        if (DataContext is not SettingsViewModel vm) return;
        try
        {
            if (vm.HasDatabasePathInputChanges)
            {
                await vm.RequestMigrateCustomDatabasePathAsync();
                return;
            }

            var startFolder = await TryGetSuggestedDatabaseFolderAsync(vm);
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Loc.T(LKeys.Settings_Picker_MigrateDbFolderTitle),
                AllowMultiple = false,
                SuggestedStartLocation = startFolder
            });
            var dir = folders.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(dir))
            {
                await vm.RequestMigrateCustomDatabasePathAsync(dir);
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<SettingsWindow>().ViewActionFailed(ex, nameof(SettingsWindow), "MigrateDatabasePath");
            vm.SetStatus(Loc.F(LKeys.Settings_Picker_MigrateDbFailed, ex.Message), SettingsStatusSeverity.Error);
        }
    }

    public async Task TriggerExportDiagnosticsBundlePickerAsync()
    {
        if (DataContext is not SettingsViewModel vm) return;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Loc.T(LKeys.Settings_Picker_ExportDiagTitle),
                SuggestedFileName = $"NetClip-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                DefaultExtension = "zip",
                FileTypeChoices = [new FilePickerFileType(Loc.T(LKeys.Settings_Picker_DiagFilter)) { Patterns = ["*.zip"] }]
            });
            var path = file?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                await vm.ExportDiagnosticsBundleAsync(path);
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<SettingsWindow>().ViewActionFailed(ex, nameof(SettingsWindow), "ExportDiagnosticsBundle");
            vm.SetStatus(Loc.F(LKeys.Settings_Picker_ExportDiagFailed, ex.Message), SettingsStatusSeverity.Error);
        }
    }
}
