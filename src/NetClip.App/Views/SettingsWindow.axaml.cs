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

namespace NetClip.App.Views;

public partial class SettingsWindow : Window
{
    private SettingsViewModel? _boundViewModel;

    public SettingsWindow()
    {
        InitializeComponent();
        BorderlessWindowResizeHelper.Attach(this);
        AddHandler(KeyDownEvent, OnSettingsKeyDownTunnel, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnSettingsKeyDownBubble, RoutingStrategies.Bubble);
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

    public SettingsWindow(SettingsViewModel vm) : this()
    {
        _boundViewModel = vm;
        DataContext = vm;
        Icon = AppIconFactory.CreateWindowIcon();
        vm.RequestClose += OnViewModelRequestClose;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        Opened += (_, _) =>
        {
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
                    vm.SetStatus($"加载运行指标失败：{ex.Message}", SettingsStatusSeverity.Error);
                }
            }, DispatcherPriority.Background);
        };
    }

    private void OnViewModelRequestClose(object? sender, EventArgs e) => Close();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.ActiveTab))
        {
            ResetContentScroll();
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
                    vm.SetStatus("请在下方开启「允许将 Windows 徽标键 (Win) 作为全局热键修饰符」后再录制 Win 组合键。", SettingsStatusSeverity.Warning);
                    e.Handled = true;
                    return;
                }

                vm.CommitRecordedHotkey(formatted);
                e.Handled = true;
                return;
            }

            vm.SetStatus(
                !vm.IsRecordingInWindow && e.KeyModifiers == KeyModifiers.None
                    ? "全局热键必须包含 Ctrl / Alt / Shift 等修饰键，请重新按键或按 Esc 取消。"
                    : "暂不支持该按键作为快捷键，请更换其他组合键或按 Esc 取消。",
                SettingsStatusSeverity.Warning);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.S)
        {
            vm.ApplyOnlyCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Ctrl+K / Ctrl+F focus cross-tab settings search (G-ENH-3)
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.K or Key.F)
        {
            SettingsSearchBox.Focus();
            SettingsSearchBox.SelectAll();
            e.Handled = true;
            return;
        }

        // Ctrl+1..6 quick tab navigation (G-UX-2)
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is >= Key.D1 and <= Key.D6)
        {
            vm.SelectTabByIndex(e.Key - Key.D1);
            e.Handled = true;
            return;
        }

        // Ctrl+Tab / Ctrl+Shift+Tab cycle tabs (G-UX-2)
        if (e.Key == Key.Tab && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            vm.SelectRelativeTab(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            e.Handled = true;
            return;
        }

        // Up/Down arrow navigation inside left sidebar (G-UX-2)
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

        vm.CancelCommand.Execute(null);
        e.Handled = true;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_boundViewModel is not null)
        {
            _boundViewModel.RequestClose -= OnViewModelRequestClose;
            _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        if (DataContext is SettingsViewModel vm)
        {
            vm.RevertLivePreviewIfUnsaved();
        }

        base.OnClosing(e);
    }

    private async void OnExportNcbakClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出 NetClip 全量备份 (.ncbak)",
                SuggestedFileName = $"netclip_backup_{DateTime.Now:yyyyMMdd}.ncbak",
                DefaultExtension = "ncbak",
                FileTypeChoices = [new FilePickerFileType("NetClip 备份包") { Patterns = ["*.ncbak", "*.zip"] }]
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
            vm.StatusBannerText = $"导出备份失败：{ex.Message}";
        }
    }

    private async void OnRestoreNcbakClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "从 NetClip 备份恢复 (.ncbak / .zip / .json)",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("NetClip 备份") { Patterns = ["*.ncbak", "*.zip", "*.json"] }]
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
            vm.StatusBannerText = $"恢复备份失败：{ex.Message}";
        }
    }

    private async void OnExportConfigJsonClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出配置 JSON",
                SuggestedFileName = "netclip_config.json",
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType("JSON 配置") { Patterns = ["*.json"] }]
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
            vm.StatusBannerText = $"导出配置失败：{ex.Message}";
        }
    }

    private async void OnImportConfigJsonClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入配置 JSON",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("JSON 配置") { Patterns = ["*.json"] }]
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
            vm.StatusBannerText = $"导入配置失败：{ex.Message}";
        }
    }

    private async void OnMigrateDbPathClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "选择新的数据库存放目录",
                AllowMultiple = false
            });
            var dir = folders.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(dir))
            {
                await vm.MigrateDatabasePathAsync(dir);
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<SettingsWindow>().ViewActionFailed(ex, nameof(SettingsWindow), "MigrateDatabasePath");
            vm.StatusBannerText = $"迁移数据库路径失败：{ex.Message}";
        }
    }

    private async void OnExportDiagnosticsBundleClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出 NetClip 脱敏诊断包 (.zip)",
                SuggestedFileName = $"NetClip-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                DefaultExtension = "zip",
                FileTypeChoices = [new FilePickerFileType("ZIP 诊断包") { Patterns = ["*.zip"] }]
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
            vm.StatusBannerText = $"导出诊断包失败：{ex.Message}";
        }
    }
}
