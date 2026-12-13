using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NetClip.App.Controls;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Services;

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
        AddHandler(PointerWheelChangedEvent, OnWindowPointerWheelChanged, RoutingStrategies.Tunnel);
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty)
            {
                SyncMaximizedChrome();
            }
            else if (args.Property == IsVisibleProperty &&
                     args.OldValue is true &&
                     args.NewValue is false &&
                     !_allowClose &&
                     DataContext is MainWindowViewModel vm)
            {
                vm.ClearSearchOnHide();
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
        if (FlickerFreeWindowPresenter.IsCloakRevealPending(this))
        {
            return;
        }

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

        Task? refreshTask = null;
        if (DataContext is MainWindowViewModel vm)
        {
            vm.ScreenMode = AppScreenMode.Workbench;
            if (!skipRefresh)
            {
                refreshTask = vm.RefreshAsync();
            }
        }

        var isFirstShow = !_hasCompletedFirstRender && !IsVisible;
        if (isFirstShow)
        {
            _hasCompletedFirstRender = true;
            WindowPlacementHelper.PrepareCenteredOnScreen(
                this,
                referenceWindow: null,
                foregroundService: _foregroundWindowService,
                fallbackTargetHwnd: previousForegroundHwnd);
            FlickerFreeWindowPresenter.Show(
                this,
                _foregroundWindowService,
                waitBeforeRenderAsync: refreshTask is null ? null : ct => refreshTask.WaitAsync(ct),
                onRevealed: FocusSearchAfterShow);
            FocusSearchAfterShow();
            return;
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        WindowPlacementHelper.EnsureWindowOnScreen(
            this,
            foregroundService: _foregroundWindowService,
            fallbackTargetHwnd: previousForegroundHwnd);

        if (!IsVisible)
        {
            Show();
        }

        Activate();
        var existingHandle = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        if (existingHandle != nint.Zero)
        {
            _foregroundWindowService?.BringWindowToFront(existingHandle);
        }

        FocusSearchAfterShow();
    }

    private void FocusSearchAfterShow()
    {
        WorkbenchControl.FocusSearch();
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
            {
                WorkbenchControl.FocusSearch();
            }
        }, DispatcherPriority.Input);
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

    private void OnWindowPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        var mods = e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta);
        if (mods != KeyModifiers.Control || Math.Abs(e.Delta.Y) <= 0.01)
        {
            return;
        }

        if (IsInsideDedicatedZoomSurface(e.Source as Visual))
        {
            return;
        }

        vm.AdjustTypographyZoom(e.Delta.Y > 0 ? +1 : -1);
        e.Handled = true;
    }

    internal static bool IsInsideDedicatedZoomSurface(Visual? source)
    {
        if (source is null)
        {
            return false;
        }

        if (source is Image || source.FindAncestorOfType<Image>() is not null)
        {
            return true;
        }

        foreach (var visual in source.GetSelfAndVisualAncestors())
        {
            if (visual is Border b && string.Equals(b.Tag as string, "InspectorImageZoomSurface", StringComparison.Ordinal))
            {
                return true;
            }

            if (visual is ScrollViewer sv && string.Equals(sv.Name, "InspectorZoomScrollViewer", StringComparison.Ordinal))
            {
                return true;
            }

            if (visual is LatexFormulaView { CompactMode: false })
            {
                return true;
            }
        }

        return false;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        if (QuickPasteWindow.TryHandleTypographyZoomKey(e, vm))
        {
            return;
        }

        var sourceTextBox = e.Source as TextBox ?? (e.Source as Visual)?.FindAncestorOfType<TextBox>();
        var isEditingText = sourceTextBox is not null;
        var s = vm.CurrentSettingsSnapshot;

        if (e.Key == Key.Escape &&
            e.KeyModifiers == KeyModifiers.None &&
            (!isEditingText || WorkbenchControl.IsSearchTextBox(sourceTextBox)) &&
            !string.IsNullOrEmpty(vm.SearchText))
        {
            vm.ClearSearchInputCommand.Execute(null);
            e.Handled = true;
            return;
        }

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
                Title = Loc.T(LKeys.Workbench_SavePngPickerTitle),
                SuggestedFileName = $"NetClip_{DateTime.Now:yyyyMMdd_HHmmss}.png",
                DefaultExtension = "png",
                FileTypeChoices = [new FilePickerFileType(Loc.T(LKeys.Workbench_PngFileType)) { Patterns = ["*.png"] }]
            });
            if (file is null) return;
            var dst = file.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(dst))
            {
                File.Copy(entry.FullImagePath, dst, overwrite: true);
                if (DataContext is MainWindowViewModel vm)
                {
                    vm.NotifyStatus(Loc.F(LKeys.Workbench_SavedImageStatus, Path.GetFileName(dst)));
                }
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<MainWindow>().ViewActionFailed(ex, nameof(MainWindow), "SaveImageAs");
            if (DataContext is MainWindowViewModel vm)
            {
                vm.NotifyStatus(Loc.F(LKeys.Workbench_SaveImageFailed, ex.Message));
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
                var reason = rendered.ErrorKind.HasValue
                    ? UserErrorMessageMapper.Default.MapLatexError(rendered.ErrorKind.Value, rendered.ErrorLimit)
                    : UserErrorMessageMapper.Default.MapLatexErrorFromRaw(rendered.ErrorMessage, rendered.ErrorLimit);
                vm.NotifyStatus(Loc.F(LKeys.Workbench_LatexPngExportFailed, reason));
                return;
            }

            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Loc.T(LKeys.Workbench_SaveLatexPngPickerTitle),
                SuggestedFileName = $"NetClip_Formula_{DateTime.Now:yyyyMMdd_HHmmss}.png",
                DefaultExtension = "png",
                FileTypeChoices = [new FilePickerFileType(Loc.T(LKeys.Workbench_PngFileType)) { Patterns = ["*.png"] }]
            });
            if (file is null) return;
            var dst = file.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(dst))
            {
                await File.WriteAllBytesAsync(dst, rendered.PngBytes);
                vm.NotifyStatus(Loc.F(LKeys.Workbench_SavedLatexPngStatus, rendered.PixelWidth, rendered.PixelHeight, Path.GetFileName(dst)));
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<MainWindow>().ViewActionFailed(ex, nameof(MainWindow), "SaveLatexPng");
            if (DataContext is MainWindowViewModel vm)
            {
                vm.NotifyStatus(UserErrorMessageMapper.Default.MapActionFailure(Loc.T(LKeys.Workbench_SaveLatexPngBtn), ex));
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
                Title = Loc.T(LKeys.Workbench_ExportSelectedPickerTitle),
                SuggestedFileName = $"NetClip_Selected_{DateTime.Now:yyyyMMdd_HHmm}.json",
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType(Loc.T(LKeys.Workbench_JsonFileType)) { Patterns = ["*.json"] }]
            });
            if (file is null) return;
            var dst = file.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(dst))
            {
                var count = await _dataTransferService.ExportSelectedJsonAsync(ids, dst);
                if (DataContext is MainWindowViewModel vm)
                {
                    vm.NotifyStatus(Loc.F(LKeys.Workbench_ExportedSelectedStatus, count));
                }
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<MainWindow>().ViewActionFailed(ex, nameof(MainWindow), "ExportSelected");
            if (DataContext is MainWindowViewModel vm)
            {
                vm.NotifyStatus(Loc.F(LKeys.Workbench_ExportSelectedFailed, ex.Message));
            }
        }
    }

    private async Task HandleRelocateBrokenFileAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T(LKeys.Workbench_RelocatePickerTitle),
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
                vm.NotifyStatus(Loc.F(LKeys.Workbench_RelocateFailed, ex.Message));
            }
        }
    }
}
