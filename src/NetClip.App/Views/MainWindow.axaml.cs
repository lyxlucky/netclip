using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;

namespace NetClip.App.Views;

/// <summary>
/// Full Win11 Desktop Workbench Window (Screen 02 / 09) with 3-pane layout,
/// Media/File Inspectors (08 / 16), and Empty/Error recovery views (17 / 18).
/// </summary>
public partial class MainWindow : Window
{
    private readonly IForegroundWindowService? _foregroundWindowService;
    private readonly IDataTransferService? _dataTransferService;
    private bool _hasCompletedFirstRender;
    private bool _allowClose;
    private long _lastDeactivatedTickMs;

    public nint CapturedTargetWindowHandle { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        BorderlessWindowResizeHelper.Attach(this);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty)
            {
                SyncMaximizedChrome();
            }
        };
        Deactivated += (_, _) =>
        {
            if (IsVisible)
            {
                _lastDeactivatedTickMs = Environment.TickCount64;
            }
        };
    }

    private void SyncMaximizedChrome()
    {
        var isMax = WindowState == WindowState.Maximized;
        WindowShellBorder.CornerRadius = isMax ? new CornerRadius(0) : new CornerRadius(8);
        WindowShellBorder.BorderThickness = isMax ? new Thickness(0) : new Thickness(1);
        WorkbenchControl.UpdateMaximizeIcon(isMax);
    }

    public MainWindow(
        MainWindowViewModel viewModel,
        IForegroundWindowService foregroundWindowService,
        IDataTransferService dataTransferService)
        : this()
    {
        _foregroundWindowService = foregroundWindowService;
        _dataTransferService = dataTransferService;
        DataContext = viewModel;
        Icon = AppIconFactory.CreateWindowIcon();

        viewModel.SaveImageAsRequested += async (_, entry) => await HandleSaveImageAsAsync(entry);
        viewModel.SaveLatexPngRequested += async (_, req) => await HandleSaveLatexPngAsync(req);
        viewModel.ExportSelectedRequested += async (_, ids) => await HandleExportSelectedAsync(ids);
        viewModel.RelocateBrokenFileRequested += async (_, _) => await HandleRelocateBrokenFileAsync();
    }

    public void AllowFinalClose() => _allowClose = true;

    public void ToggleFromTray(nint previousForegroundHwnd = 0)
    {
        if (IsVisible && WindowState != WindowState.Minimized &&
            (IsActive || TrayWindowAnchorHelper.ShouldSuppressToggleAfterDeactivate(
                _lastDeactivatedTickMs,
                Environment.TickCount64,
                TrayWindowAnchorHelper.TrayClickDeactivateDebounceMs)))
        {
            Hide();
            return;
        }

        ShowWorkbench(previousForegroundHwnd);
    }

    public void ShowWorkbench(nint previousForegroundHwnd = 0, bool skipRefresh = false)
    {
        if (previousForegroundHwnd != 0)
        {
            CapturedTargetWindowHandle = previousForegroundHwnd;
        }
        else
        {
            var fg = _foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero;
            if (fg != 0)
            {
                CapturedTargetWindowHandle = fg;
            }
        }

        if (DataContext is MainWindowViewModel vm)
        {
            vm.ScreenMode = AppScreenMode.Workbench;
            if (!skipRefresh)
            {
                _ = vm.RefreshAsync();
            }
        }

        var isFirstShow = !_hasCompletedFirstRender && !IsVisible;
        if (isFirstShow)
        {
            // Cloak the HWND via DWMWA_CLOAK before Show() so Windows 11 DWM never flashes an
            // empty border/shadow while Avalonia loads fonts and commits its first Skia/GPU frame.
            var preHandle = TryGetPlatformHandle()?.Handle ?? nint.Zero;
            if (preHandle != nint.Zero)
            {
                _foregroundWindowService?.SetWindowCloaked(preHandle, true);
            }

            Show();
            _hasCompletedFirstRender = true;

            Dispatcher.UIThread.Post(() =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    var handle = TryGetPlatformHandle()?.Handle ?? nint.Zero;
                    if (handle != nint.Zero)
                    {
                        _foregroundWindowService?.SetWindowCloaked(handle, false);
                    }

                    if (IsVisible)
                    {
                        Activate();
                        if (handle != nint.Zero)
                        {
                            _foregroundWindowService?.BringWindowToFront(handle);
                        }
                    }
                }, DispatcherPriority.Background);
            }, DispatcherPriority.Render);
            return;
        }

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        var existingHandle = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        if (existingHandle != nint.Zero)
        {
            _foregroundWindowService?.BringWindowToFront(existingHandle);
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        var isEditingText = e.Source is TextBox;
        var s = vm.CurrentSettingsSnapshot;

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.F)
        {
            WorkbenchControl.FocusSearch();
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.OemComma)
        {
            vm.RequestOpenSettingsWindowCommand.Execute("general");
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.E)
        {
            vm.RequestEditClipModalCommand.Execute(vm.SelectedEntry);
            e.Handled = true;
            return;
        }

        if (InWindowShortcutMatcher.Matches(e, s.InWindowPinShortcut, Key.P, KeyModifiers.Control))
        {
            vm.TogglePinCommand.Execute(vm.SelectedEntry);
            e.Handled = true;
            return;
        }

        if (InWindowShortcutMatcher.Matches(e, s.InWindowMergePasteShortcut, Key.M, KeyModifiers.Control))
        {
            vm.MergePasteCheckedCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Z && vm.HasUndoableDeletion && !isEditingText)
        {
            vm.UndoLastDeletionCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (!isEditingText &&
            InWindowShortcutMatcher.Matches(e, s.InWindowLightboxShortcut, Key.Space, KeyModifiers.None) &&
            vm.SelectedEntry is { IsImage: true })
        {
            vm.RequestOpenLightboxCommand.Execute(vm.SelectedEntry);
            e.Handled = true;
            return;
        }

        if (!isEditingText && e.Key == Key.Delete)
        {
            vm.DeleteCheckedOrSelectedCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (!isEditingText && InWindowShortcutMatcher.Matches(e, s.InWindowPlainPasteShortcut, Key.Enter, KeyModifiers.Shift))
        {
            vm.CopyPlainSelectedCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (!isEditingText && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            vm.PasteSelectedCommand.Execute(null);
            e.Handled = true;
        }
    }

    private async Task HandleSaveImageAsAsync(ClipboardEntryViewModel entry)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(entry.FullImagePath) || !File.Exists(entry.FullImagePath)) return;
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "另存为 PNG 图片",
                SuggestedFileName = $"NetClip_{DateTime.Now:yyyyMMdd_HHmmss}.png",
                DefaultExtension = "png",
                FileTypeChoices = [new FilePickerFileType("PNG 图片") { Patterns = ["*.png"] }]
            });
            if (file is null) return;
            var dst = file.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(dst))
            {
                File.Copy(entry.FullImagePath, dst, overwrite: true);
                if (DataContext is MainWindowViewModel vm)
                {
                    vm.NotifyStatus($"已保存图片至 {Path.GetFileName(dst)}");
                }
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<MainWindow>().ViewActionFailed(ex, nameof(MainWindow), "SaveImageAs");
            if (DataContext is MainWindowViewModel vm)
            {
                vm.NotifyStatus($"保存图片失败：{ex.Message}");
            }
        }
    }

    private async Task HandleSaveLatexPngAsync(SaveLatexPngRequestEventArgs req)
    {
        try
        {
            if (DataContext is not MainWindowViewModel vm) return;
            var rendered = await vm.RenderLatexForExportAsync(req.FormulaExpression, req.Options);
            if (!rendered.Succeeded || rendered.PngBytes is null || rendered.PngBytes.Length == 0)
            {
                vm.NotifyStatus($"公式 PNG 导出失败：{rendered.ErrorMessage ?? "未知错误"}");
                return;
            }

            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "另存为高清 LaTeX PNG 图片",
                SuggestedFileName = $"NetClip_Formula_{DateTime.Now:yyyyMMdd_HHmmss}.png",
                DefaultExtension = "png",
                FileTypeChoices = [new FilePickerFileType("PNG 图片") { Patterns = ["*.png"] }]
            });
            if (file is null) return;
            var dst = file.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(dst))
            {
                await File.WriteAllBytesAsync(dst, rendered.PngBytes);
                vm.NotifyStatus($"已保存公式图片 ({rendered.PixelWidth} × {rendered.PixelHeight}) 至 {Path.GetFileName(dst)}");
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<MainWindow>().ViewActionFailed(ex, nameof(MainWindow), "SaveLatexPng");
            if (DataContext is MainWindowViewModel vm)
            {
                vm.NotifyStatus($"保存公式图片失败：{ex.Message}");
            }
        }
    }

    private async Task HandleExportSelectedAsync(IReadOnlyList<long> ids)
    {
        try
        {
            if (_dataTransferService is null || ids.Count == 0) return;
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出选中剪辑",
                SuggestedFileName = $"NetClip_Selected_{DateTime.Now:yyyyMMdd_HHmm}.json",
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType("JSON 文件") { Patterns = ["*.json"] }]
            });
            if (file is null) return;
            var dst = file.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(dst))
            {
                var count = await _dataTransferService.ExportSelectedJsonAsync(ids, dst);
                if (DataContext is MainWindowViewModel vm)
                {
                    vm.NotifyStatus($"已导出 {count} 条选中剪辑");
                }
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<MainWindow>().ViewActionFailed(ex, nameof(MainWindow), "ExportSelected");
            if (DataContext is MainWindowViewModel vm)
            {
                vm.NotifyStatus($"导出选中剪辑失败：{ex.Message}");
            }
        }
    }

    private async Task HandleRelocateBrokenFileAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "重新定位失效文件",
                AllowMultiple = false
            });
            var picked = files.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(picked) && DataContext is MainWindowViewModel vm)
            {
                await vm.RelocateSelectedBrokenFileAsync(picked);
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<MainWindow>().ViewActionFailed(ex, nameof(MainWindow), "RelocateBrokenFile");
            if (DataContext is MainWindowViewModel vm)
            {
                vm.NotifyStatus($"重新定位文件失败：{ex.Message}");
            }
        }
    }
}
