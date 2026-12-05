using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;

namespace NetClip.App.Views;

public partial class TrayPopoverWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private readonly IForegroundWindowService _foregroundWindowService;
    private DateTimeOffset _shownAtUtc = DateTimeOffset.MinValue;
    private nint _previousForegroundHwnd;
    private bool _allowClose;

    public event EventHandler<AppScreenMode>? OpenMainModeRequested;

    public TrayPopoverWindow()
    {
        InitializeComponent();
        _viewModel = null!;
        _foregroundWindowService = null!;
    }

    public TrayPopoverWindow(
        MainWindowViewModel viewModel,
        IForegroundWindowService foregroundWindowService)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _foregroundWindowService = foregroundWindowService;
        DataContext = _viewModel;
        ApplyBlurIntensity(_viewModel.SelectedBlurIntensity);

        Opened += (_, _) =>
        {
            var hwnd = TryGetPlatformHandle()?.Handle ?? 0;
            if (hwnd != 0)
            {
                _foregroundWindowService.TryEnableRoundedGlassWindow(hwnd);
            }
        };

        Deactivated += (_, _) =>
        {
            if ((DateTimeOffset.UtcNow - _shownAtUtc).TotalMilliseconds >= 350)
            {
                Hide();
            }
        };

        Closing += (_, e) =>
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                Hide();
            }
        };
    }

    public void ApplyBlurIntensity(string? blurIntensity)
    {
        TransparencyLevelHint = GlassAppearanceHelper.ResolveTransparencyLevels(blurIntensity);
    }

    public void ForceCloseForShutdown()
    {
        _allowClose = true;
        Close();
    }

    public void ToggleNearTray()
    {
        if (IsVisible)
        {
            Hide();
            return;
        }

        _previousForegroundHwnd = _foregroundWindowService.CaptureForegroundWindow();
        _shownAtUtc = DateTimeOffset.UtcNow;
        _ = _viewModel.RefreshAsync();

        Show();
        PositionBottomRight();
        Topmost = true;
        Activate();

        var hwnd = TryGetPlatformHandle()?.Handle ?? 0;
        if (hwnd != 0)
        {
            _foregroundWindowService.TryEnableRoundedGlassWindow(hwnd);
            _foregroundWindowService.BringWindowToFront(hwnd);
        }

        // Re-position after SizeToContent finishes measuring height
        Dispatcher.UIThread.Post(PositionBottomRight, DispatcherPriority.Render);
    }

    private void PositionBottomRight()
    {
        var screen = Screens.Primary;
        if (screen is null) return;

        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var w = (int)((Bounds.Width > 0 ? Bounds.Width : Width) * scale);
        var h = (int)((Bounds.Height > 0 ? Bounds.Height : 460) * scale);
        var margin = (int)(12 * scale);

        Position = new PixelPoint(
            area.X + area.Width - w - margin,
            area.Y + area.Height - h - margin);
    }

    private void OnOpenQuickPasteClick(object? sender, RoutedEventArgs e)
    {
        Hide();
        OpenMainModeRequested?.Invoke(this, AppScreenMode.QuickPaste);
    }

    private void OnOpenWorkbenchClick(object? sender, RoutedEventArgs e)
    {
        Hide();
        OpenMainModeRequested?.Invoke(this, AppScreenMode.Workbench);
    }

    private void OnOpenGroupsClick(object? sender, RoutedEventArgs e)
    {
        Hide();
        OpenMainModeRequested?.Invoke(this, AppScreenMode.GroupsRules);
    }

    private void OnOpenPreferencesClick(object? sender, RoutedEventArgs e)
    {
        Hide();
        OpenMainModeRequested?.Invoke(this, AppScreenMode.Preferences);
    }

    private void OnCloseAfterClick(object? sender, RoutedEventArgs e)
    {
        Hide();
    }

    private async void OnRecentClipClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ClipboardEntryViewModel clip })
        {
            var targetHwnd = _previousForegroundHwnd;
            Hide();
            await _viewModel.ActivateEntryAsync(clip, allowAutoPaste: false);
            if (_viewModel.AutoPasteOnSelect && targetHwnd != 0)
            {
                await _foregroundWindowService.RestoreAndPasteAsync(targetHwnd);
            }
        }
    }
}
