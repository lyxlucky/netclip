using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.App.Views;

public partial class MainWindow : Window
{
    private const double QuickPasteWidth = 660;
    private const double QuickPasteHeight = 540;
    private const double WorkbenchWidth = 1080;
    private const double WorkbenchHeight = 680;
    private const double ResizeBorderThickness = 7;

    private readonly MainWindowViewModel _viewModel;
    private readonly IForegroundWindowService _foregroundWindowService;
    private readonly IAppLogger _logger;
    private nint _previousForegroundHwnd;
    private bool _allowClose;
    private DateTimeOffset _lastShownAtUtc = DateTimeOffset.MinValue;
    private AppScreenMode _lastGeometryMode = AppScreenMode.QuickPaste;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = null!;
        _foregroundWindowService = null!;
        _logger = NullAppLogger.Instance;
    }

    public MainWindow(
        MainWindowViewModel viewModel,
        IForegroundWindowService foregroundWindowService,
        IAppLogger? logger = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _foregroundWindowService = foregroundWindowService;
        _logger = logger ?? NullAppLogger.Instance;
        DataContext = _viewModel;
        ApplyBlurIntensity(_viewModel.SelectedBlurIntensity);

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.HideAndPasteRequested += OnHideAndPasteRequested;
        _viewModel.ScreenModeChanged += OnScreenModeChanged;

        WorkbenchControl.DragChromeRequested += (_, e) => BeginMoveDrag(e);
        WorkbenchControl.HideRequested += (_, _) => HidePanel();
        DetailEditControl.DragChromeRequested += (_, e) => BeginMoveDrag(e);
        GroupsRulesControl.DragChromeRequested += (_, e) => BeginMoveDrag(e);
        PreferencesControl.DragChromeRequested += (_, e) => BeginMoveDrag(e);

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Opened += OnWindowOpened;
        Deactivated += OnWindowDeactivated;
        Closing += OnWindowClosing;
    }

    public void ApplyBlurIntensity(string? blurIntensity)
    {
        TransparencyLevelHint = GlassAppearanceHelper.ResolveTransparencyLevels(blurIntensity);
    }

    public void ForceCloseForShutdown()
    {
        PersistCurrentWindowBounds();
        _allowClose = true;
        Close();
    }

    public void ToggleFloatingPanel(nint capturedForegroundHwnd = 0, AppScreenMode targetMode = AppScreenMode.QuickPaste)
    {
        if (IsVisible && _viewModel.ScreenMode == targetMode)
        {
            HidePanel();
            return;
        }

        ShowInMode(targetMode, capturedForegroundHwnd);
    }

    public void ShowInMode(AppScreenMode mode, nint capturedForegroundHwnd = 0)
    {
        if (!IsVisible)
        {
            _previousForegroundHwnd = capturedForegroundHwnd != 0
                ? capturedForegroundHwnd
                : _foregroundWindowService.CaptureForegroundWindow();
            _viewModel.TargetAppName = _foregroundWindowService.GetProcessNameForWindow(_previousForegroundHwnd)
                ?? _foregroundWindowService.GetForegroundProcessName()
                ?? string.Empty;
        }
        else
        {
            PersistCurrentWindowBounds();
        }

        _viewModel.ScreenMode = mode;
        _lastGeometryMode = mode;
        ApplyWindowGeometry(mode);

        _lastShownAtUtc = DateTimeOffset.UtcNow;
        WindowState = WindowState.Normal;
        PositionOnScreen(mode, _previousForegroundHwnd);
        Show();
        Topmost = true;
        Activate();

        var hwnd = TryGetPlatformHandle()?.Handle ?? 0;
        if (hwnd != 0)
        {
            _foregroundWindowService.TryEnableRoundedGlassWindow(hwnd);
            _foregroundWindowService.BringWindowToFront(hwnd);
        }

        _ = _viewModel.RefreshAsync();
        FocusPrimaryInputForMode(mode);
    }

    public void HidePanel()
    {
        if (IsVisible)
        {
            PersistCurrentWindowBounds();
            Hide();
        }
    }

    private void PersistCurrentWindowBounds()
    {
        if (!IsVisible || WindowState != WindowState.Normal)
        {
            return;
        }

        var w = Bounds.Width > 0 ? Bounds.Width : Width;
        var h = Bounds.Height > 0 ? Bounds.Height : Height;
        if (w < MinWidth || h < MinHeight)
        {
            return;
        }

        _ = _viewModel.SaveWindowBoundsAsync(_lastGeometryMode, Position.X, Position.Y, w, h);
    }

    private void ApplyWindowGeometry(AppScreenMode mode)
    {
        var settings = _viewModel.CurrentSettings;
        if (mode == AppScreenMode.QuickPaste)
        {
            Width = settings.SavedQuickPasteWidth is >= 520 and <= 1600
                ? settings.SavedQuickPasteWidth.Value
                : QuickPasteWidth;
            Height = settings.SavedQuickPasteHeight is >= 400 and <= 1200
                ? settings.SavedQuickPasteHeight.Value
                : QuickPasteHeight;
        }
        else
        {
            Width = settings.SavedWorkbenchWidth is >= 780 and <= 2200
                ? settings.SavedWorkbenchWidth.Value
                : WorkbenchWidth;
            Height = settings.SavedWorkbenchHeight is >= 520 and <= 1500
                ? settings.SavedWorkbenchHeight.Value
                : WorkbenchHeight;
        }
    }

    private void PositionOnScreen(AppScreenMode mode, nint targetHwnd)
    {
        var settings = _viewModel.CurrentSettings;
        var effectivePositionMode = mode == AppScreenMode.QuickPaste
            ? settings.WindowPositionMode
            : (settings.WindowPositionMode == WindowPositionMode.RememberLast
                ? WindowPositionMode.RememberLast
                : WindowPositionMode.CenterScreen);

        ScreenPoint? caretPt = effectivePositionMode == WindowPositionMode.AtCaret
            ? _foregroundWindowService.TryGetCaretScreenPosition(targetHwnd)
            : null;
        ScreenPoint? cursorPt = effectivePositionMode is WindowPositionMode.AtCaret or WindowPositionMode.AtCursor
            ? _foregroundWindowService.TryGetCursorScreenPosition()
            : null;

        PixelPoint? savedPos = mode == AppScreenMode.QuickPaste
            ? (settings.SavedQuickPasteX.HasValue && settings.SavedQuickPasteY.HasValue
                ? new PixelPoint(settings.SavedQuickPasteX.Value, settings.SavedQuickPasteY.Value)
                : null)
            : (settings.SavedWorkbenchX.HasValue && settings.SavedWorkbenchY.HasValue
                ? new PixelPoint(settings.SavedWorkbenchX.Value, settings.SavedWorkbenchY.Value)
                : null);

        var anchorPoint = caretPt is not null
            ? new PixelPoint(caretPt.Value.X, caretPt.Value.Y)
            : (cursorPt is not null
                ? new PixelPoint(cursorPt.Value.X, cursorPt.Value.Y)
                : savedPos);

        var screen = (anchorPoint.HasValue ? Screens.ScreenFromPoint(anchorPoint.Value) : null)
            ?? Screens.ScreenFromWindow(this)
            ?? Screens.Primary;
        if (screen is null) return;

        var scale = screen.Scaling;
        var pixelWidth = (int)Math.Round(Width * scale);
        var pixelHeight = (int)Math.Round(Height * scale);

        Position = WindowPlacementHelper.ComputeWindowPosition(
            effectivePositionMode,
            screen.WorkingArea,
            pixelWidth,
            pixelHeight,
            caretPt,
            cursorPt,
            savedPos);
    }

    private void FocusPrimaryInputForMode(AppScreenMode mode)
    {
        Dispatcher.UIThread.Post(() =>
        {
            switch (mode)
            {
                case AppScreenMode.QuickPaste:
                    QuickPasteControl.FocusSearch();
                    break;
                case AppScreenMode.Workbench:
                    WorkbenchControl.FocusSearch();
                    break;
                case AppScreenMode.DetailEdit:
                    DetailEditControl.FocusEditor();
                    break;
            }
        }, DispatcherPriority.Input);
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        var hwnd = TryGetPlatformHandle()?.Handle ?? 0;
        if (hwnd != 0)
        {
            _foregroundWindowService.TryEnableRoundedGlassWindow(hwnd);
        }
    }

    private void OnScreenModeChanged(object? sender, AppScreenMode mode)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && _lastGeometryMode != mode)
            {
                PersistCurrentWindowBounds();
            }

            _lastGeometryMode = mode;
            ApplyWindowGeometry(mode);
            PositionOnScreen(mode, _previousForegroundHwnd);
            FocusPrimaryInputForMode(mode);
        });
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedEntry) && _viewModel.SelectedEntry is not null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                QuickPasteControl.ScrollSelectedIntoView(_viewModel.SelectedEntry);
                WorkbenchControl.ScrollSelectedIntoView(_viewModel.SelectedEntry);
            });
        }
    }

    private async void OnHideAndPasteRequested(object? sender, PasteActionRequestedEventArgs e)
    {
        var targetHwnd = _previousForegroundHwnd;
        var keepOpen = _viewModel.IsAlwaysOpenLocked;

        if (!keepOpen)
        {
            HidePanel();
        }

        if (!e.AutoPaste)
        {
            return;
        }

        try
        {
            var settings = _viewModel.CurrentSettings;
            var targetProcess = _foregroundWindowService.GetProcessNameForWindow(targetHwnd) ?? _viewModel.TargetAppName;
            var shortcut = settings.ResolvePasteShortcut(targetProcess);
            var result = await _foregroundWindowService.RestoreAndPasteAsync(targetHwnd, shortcut, settings.PasteDelayMs);

            if (result.BlockedByElevation)
            {
                var procLabel = string.IsNullOrWhiteSpace(result.TargetProcessName) ? "目标应用" : result.TargetProcessName;
                _logger.LogWarning(nameof(MainWindow), $"UIPI blocked SendInput to elevated window '{procLabel}'.");
                Dispatcher.UIThread.Post(() =>
                {
                    if (!IsVisible)
                    {
                        Show();
                        Topmost = true;
                    }

                    _viewModel.NotifyStatus($"目标窗口 ({procLabel}) 以管理员运行，已复制到剪贴板，请手动粘贴");
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(nameof(MainWindow), "Failed to restore foreground window and auto-paste.", ex);
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        // Only auto-hide the compact QuickPaste popup on blur when NOT locked with Ctrl+Space
        if (_viewModel.ScreenMode != AppScreenMode.QuickPaste || _viewModel.IsAlwaysOpenLocked)
        {
            return;
        }

        if ((DateTimeOffset.UtcNow - _lastShownAtUtc).TotalMilliseconds < 450)
        {
            return;
        }

        HidePanel();
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            HidePanel();
        }
    }

    private WindowEdge? HitTestResizeEdge(Point pos)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0) return null;

        var left = pos.X <= ResizeBorderThickness;
        var right = pos.X >= w - ResizeBorderThickness;
        var top = pos.Y <= ResizeBorderThickness;
        var bottom = pos.Y >= h - ResizeBorderThickness;

        if (top && left) return WindowEdge.NorthWest;
        if (top && right) return WindowEdge.NorthEast;
        if (bottom && left) return WindowEdge.SouthWest;
        if (bottom && right) return WindowEdge.SouthEast;
        if (left) return WindowEdge.West;
        if (right) return WindowEdge.East;
        if (top) return WindowEdge.North;
        if (bottom) return WindowEdge.South;
        return null;
    }

    private void OnWindowEdgePointerMoved(object? sender, PointerEventArgs e)
    {
        var edge = HitTestResizeEdge(e.GetPosition(this));
        Cursor = edge switch
        {
            WindowEdge.NorthWest or WindowEdge.SouthEast => new Cursor(StandardCursorType.TopLeftCorner),
            WindowEdge.NorthEast or WindowEdge.SouthWest => new Cursor(StandardCursorType.TopRightCorner),
            WindowEdge.West or WindowEdge.East => new Cursor(StandardCursorType.SizeWestEast),
            WindowEdge.North or WindowEdge.South => new Cursor(StandardCursorType.SizeNorthSouth),
            _ => Cursor.Default
        };
    }

    private void OnWindowEdgePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var edge = HitTestResizeEdge(e.GetPosition(this));
        if (edge.HasValue)
        {
            BeginResizeDrag(edge.Value, e);
            e.Handled = true;
        }
    }

    private void OnOuterSurfacePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled) return;

        // Allow dragging QuickPaste popup by empty glass area
        if (_viewModel.ScreenMode == AppScreenMode.QuickPaste &&
            e.Source is Border &&
            e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    private async void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // Ctrl+Space: toggle Keep-Open / Always-On-Top lock (Ditto signature shortcut)
        if (ctrl && e.Key == Key.Space)
        {
            _viewModel.ToggleAlwaysOpenLockCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // DetailEdit mode: keep normal text editing intact, intercept Esc / Ctrl+S / Ctrl+Enter
        if (_viewModel.ScreenMode == AppScreenMode.DetailEdit)
        {
            if (e.Key == Key.Escape)
            {
                _viewModel.OpenWorkbenchCommand.Execute(null);
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.S)
            {
                await _viewModel.SaveDetailEditCommand.ExecuteAsync(null);
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.Enter)
            {
                await _viewModel.SaveAndPasteDetailEditCommand.ExecuteAsync(null);
                e.Handled = true;
            }

            return;
        }

        // GroupsRules & Preferences: Esc returns to Workbench
        if (_viewModel.ScreenMode is AppScreenMode.GroupsRules or AppScreenMode.Preferences)
        {
            if (e.Key == Key.Escape)
            {
                _viewModel.OpenWorkbenchCommand.Execute(null);
                e.Handled = true;
            }

            return;
        }

        // QuickPaste & Workbench navigation
        var searchFocused = _viewModel.ScreenMode == AppScreenMode.QuickPaste
            ? QuickPasteControl.IsSearchFocused
            : WorkbenchControl.IsSearchFocused;

        switch (e.Key)
        {
            case Key.Escape:
                if (!string.IsNullOrEmpty(_viewModel.SearchText))
                {
                    _viewModel.SearchText = string.Empty;
                }
                else
                {
                    HidePanel();
                }

                e.Handled = true;
                return;

            case Key.Down:
                _viewModel.MoveSelection(+1);
                e.Handled = true;
                return;

            case Key.Up:
                _viewModel.MoveSelection(-1);
                e.Handled = true;
                return;

            case Key.Enter:
                // Shift+Enter: strip rich formatting and paste as plain text
                await _viewModel.ActivateEntryAsync(_viewModel.SelectedEntry, allowAutoPaste: true, forcePlainText: shift);
                e.Handled = true;
                return;

            case Key.Space when !searchFocused && _viewModel.ScreenMode == AppScreenMode.QuickPaste:
                _viewModel.OpenWorkbenchCommand.Execute(null);
                e.Handled = true;
                return;

            case Key.F2:
                _viewModel.OpenDetailEditCommand.Execute(_viewModel.SelectedEntry);
                e.Handled = true;
                return;

            case Key.Delete when !searchFocused || string.IsNullOrEmpty(_viewModel.SearchText):
                await _viewModel.DeleteEntryCommand.ExecuteAsync(_viewModel.SelectedEntry);
                e.Handled = true;
                return;
        }

        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.F:
                    FocusPrimaryInputForMode(_viewModel.ScreenMode);
                    e.Handled = true;
                    return;

                case Key.E:
                    _viewModel.OpenDetailEditCommand.Execute(_viewModel.SelectedEntry);
                    e.Handled = true;
                    return;

                case Key.P:
                    await _viewModel.TogglePinCommand.ExecuteAsync(_viewModel.SelectedEntry);
                    e.Handled = true;
                    return;

                case Key.OemComma:
                    _viewModel.OpenPreferencesCommand.Execute(null);
                    e.Handled = true;
                    return;

                case >= Key.D1 and <= Key.D9:
                    var index = (int)(e.Key - Key.D1) + 1;
                    await _viewModel.QuickPasteByIndexAsync(index, allowAutoPaste: true, forcePlainText: shift);
                    e.Handled = true;
                    return;
            }
        }
    }
}
