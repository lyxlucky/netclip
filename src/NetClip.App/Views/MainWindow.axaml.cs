using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;

namespace NetClip.App.Views;

public partial class MainWindow : Window
{
    private const double QuickPasteWidth = 660;
    private const double QuickPasteHeight = 540;
    private const double WorkbenchWidth = 1080;
    private const double WorkbenchHeight = 680;

    private readonly MainWindowViewModel _viewModel;
    private readonly IForegroundWindowService _foregroundWindowService;
    private nint _previousForegroundHwnd;
    private bool _allowClose;
    private DateTimeOffset _lastShownAtUtc = DateTimeOffset.MinValue;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = null!;
        _foregroundWindowService = null!;
    }

    public MainWindow(
        MainWindowViewModel viewModel,
        IForegroundWindowService foregroundWindowService)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _foregroundWindowService = foregroundWindowService;
        DataContext = _viewModel;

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

    public void ForceCloseForShutdown()
    {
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
            _viewModel.TargetAppName = _foregroundWindowService.GetForegroundProcessName() ?? string.Empty;
        }

        _viewModel.ScreenMode = mode;
        ApplyWindowGeometry(mode);

        _lastShownAtUtc = DateTimeOffset.UtcNow;
        WindowState = WindowState.Normal;
        PositionOnScreen();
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
            Hide();
        }
    }

    private void ApplyWindowGeometry(AppScreenMode mode)
    {
        if (mode == AppScreenMode.QuickPaste)
        {
            Width = QuickPasteWidth;
            Height = QuickPasteHeight;
        }
        else
        {
            Width = WorkbenchWidth;
            Height = WorkbenchHeight;
        }
    }

    private void PositionOnScreen()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null) return;

        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var pixelWidth = (int)(Width * scale);
        var pixelHeight = (int)(Height * scale);

        var x = area.X + Math.Max(16, (area.Width - pixelWidth) / 2);
        var y = area.Y + Math.Max(20, (area.Height - pixelHeight) / 3);
        Position = new PixelPoint(x, y);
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
            ApplyWindowGeometry(mode);
            PositionOnScreen();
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
        HidePanel();

        if (e.AutoPaste)
        {
            try
            {
                await _foregroundWindowService.RestoreAndPasteAsync(targetHwnd);
            }
            catch
            {
            }
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        // Only auto-hide the compact QuickPaste popup on blur; full workbench / editor / preferences stay open until user hides
        if (_viewModel.ScreenMode != AppScreenMode.QuickPaste)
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

    private void OnOuterSurfacePointerPressed(object? sender, PointerPressedEventArgs e)
    {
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
                await _viewModel.ActivateEntryAsync(_viewModel.SelectedEntry, allowAutoPaste: !shift);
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
                    await _viewModel.QuickPasteByIndexAsync(index, allowAutoPaste: !shift);
                    e.Handled = true;
                    return;
            }
        }
    }
}
