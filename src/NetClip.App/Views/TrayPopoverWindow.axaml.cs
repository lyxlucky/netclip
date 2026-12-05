using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.App.Views;

/// <summary>
/// Fluent System Tray Popover Menu with cascading LAN Peers submenu (Screen 07 / 15).
/// </summary>
public partial class TrayPopoverWindow : Window
{
    private const double CollapsedWidth = 348; // 320px card + 28px horizontal shadow buffer
    private const double SubmenuExpansionWidth = 270; // 260px submenu + 10px gap
    private const double ExpandedWidth = CollapsedWidth + SubmenuExpansionWidth;

    private readonly IForegroundWindowService? _foregroundWindowService;
    private nint _capturedTargetWindowHandle;
    private long _lastDeactivatedTickMs;
    private double _lastMeasuredHeightDip = TrayWindowAnchorHelper.DefaultEstimatedPopoverHeightDip;
    private int _lastAnchoredHeightPx;
    private TaskbarEdge _currentTaskbarEdge = TaskbarEdge.Bottom;
    private TraySubmenuSide _activeSubmenuSide = TraySubmenuSide.Left;
    private CancellationTokenSource? _autoHideCts;
    private bool _allowClose;

    public nint CapturedTargetWindowHandle => _capturedTargetWindowHandle;

    public TrayPopoverWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPopoverKeyDown, RoutingStrategies.Tunnel);

        PropertyChanged += (_, args) =>
        {
            if (args.Property == BoundsProperty && IsVisible)
            {
                ReanchorIfHeightChanged();
            }
        };

        Deactivated += (_, _) =>
        {
            if (IsVisible)
            {
                _lastDeactivatedTickMs = Environment.TickCount64;
                CancelAutoHide();
                ResetTransientStates();
                Hide();
            }
        };
    }

    public TrayPopoverWindow(MainWindowViewModel viewModel, IForegroundWindowService foregroundWindowService)
        : this()
    {
        _foregroundWindowService = foregroundWindowService;
        DataContext = viewModel;
        Icon = AppIconFactory.CreateWindowIcon();
    }

    public void AllowFinalClose() => _allowClose = true;

    public void ToggleNearTray()
    {
        if (IsVisible)
        {
            CancelAutoHide();
            ResetTransientStates();
            Hide();
            return;
        }

        // Prevent the classic Windows tray race: Deactivated hides the popover right before TrayIcon.Clicked fires
        if (TrayWindowAnchorHelper.ShouldSuppressToggleAfterDeactivate(_lastDeactivatedTickMs, Environment.TickCount64))
        {
            return;
        }

        CancelAutoHide();
        ResetTransientStates();
        _capturedTargetWindowHandle = _foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero;

        if (DataContext is MainWindowViewModel vm)
        {
            vm.ClearTrayFeedback();
            _ = vm.RefreshAsync();
            _ = vm.RefreshLanPeersAsync();
        }

        // Pre-position BEFORE Show() using last measured height (default 430 DIP) to eliminate first-open jump
        PositionNearTrayAndUpdateSubmenuSide();

        Show();
        Activate();
        var handle = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        if (handle != nint.Zero)
        {
            _foregroundWindowService?.BringWindowToFront(handle);
        }

        OpenQuickPasteButton.Focus();
    }

    private void OnPopoverKeyDown(object? sender, KeyEventArgs e)
    {
        var expandKey = _activeSubmenuSide == TraySubmenuSide.Left ? Key.Left : Key.Right;
        var collapseKey = _activeSubmenuSide == TraySubmenuSide.Left ? Key.Right : Key.Left;

        if (e.Key == Key.Escape)
        {
            if (DataContext is MainWindowViewModel { IsConfirmingClearHistory: true } vm)
            {
                vm.CancelClearUnpinnedCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (LanSubmenuPanel.IsVisible)
            {
                SetLanSubmenuExpanded(false, reposition: true);
                LanPeersToggleButton.Focus();
                e.Handled = true;
                return;
            }

            CancelAutoHide();
            ResetTransientStates();
            Hide();
            e.Handled = true;
            return;
        }

        if (e.Key == expandKey && LanPeersToggleButton.IsFocused && !LanSubmenuPanel.IsVisible)
        {
            SetLanSubmenuExpanded(true, reposition: true);
            FocusFirstButtonIn(LanSubmenuPanel);
            e.Handled = true;
            return;
        }

        if (e.Key == collapseKey && LanSubmenuPanel.IsVisible && IsFocusInside(LanSubmenuPanel))
        {
            SetLanSubmenuExpanded(false, reposition: true);
            LanPeersToggleButton.Focus();
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Down or Key.Up)
        {
            var container = LanSubmenuPanel.IsVisible && IsFocusInside(LanSubmenuPanel)
                ? (Visual)LanSubmenuPanel
                : PrimaryMenuItemsPanel;
            MoveMenuFocusIn(container, e.Key == Key.Down ? 1 : -1);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Home or Key.End)
        {
            var container = LanSubmenuPanel.IsVisible && IsFocusInside(LanSubmenuPanel)
                ? (Visual)LanSubmenuPanel
                : PrimaryMenuItemsPanel;
            MoveMenuFocusToEdge(container, toStart: e.Key == Key.Home);
            e.Handled = true;
        }
    }

    private static List<Button> GetFocusableButtonsIn(Visual container)
        => container.GetVisualDescendants()
            .OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.Focusable)
            .ToList();

    private static bool IsFocusInside(Visual container)
        => container.GetVisualDescendants().OfType<Button>().Any(b => b.IsFocused);

    private static void FocusFirstButtonIn(Visual container)
    {
        var buttons = GetFocusableButtonsIn(container);
        if (buttons.Count > 0)
        {
            buttons[0].Focus();
        }
    }

    private static void MoveMenuFocusIn(Visual container, int delta)
    {
        var buttons = GetFocusableButtonsIn(container);
        if (buttons.Count == 0)
        {
            return;
        }

        var currentIndex = buttons.FindIndex(b => b.IsFocused);
        var nextIndex = currentIndex < 0
            ? (delta > 0 ? 0 : buttons.Count - 1)
            : (currentIndex + delta + buttons.Count) % buttons.Count;
        buttons[nextIndex].Focus();
    }

    private static void MoveMenuFocusToEdge(Visual container, bool toStart)
    {
        var buttons = GetFocusableButtonsIn(container);
        if (buttons.Count == 0)
        {
            return;
        }

        buttons[toStart ? 0 : buttons.Count - 1].Focus();
    }

    private void ResetTransientStates()
    {
        SetLanSubmenuExpanded(false, reposition: false);
        if (DataContext is MainWindowViewModel vm)
        {
            if (vm.IsConfirmingClearHistory)
            {
                vm.CancelClearUnpinnedCommand.Execute(null);
            }

            vm.ClearTrayFeedback();
        }
    }

    private void CancelAutoHide()
    {
        _autoHideCts?.Cancel();
        _autoHideCts?.Dispose();
        _autoHideCts = null;
    }

    private void ScheduleAutoHideAfterFeedback(int delayMs = 1150)
    {
        CancelAutoHide();
        var cts = new CancellationTokenSource();
        _autoHideCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (!cts.IsCancellationRequested && IsVisible)
                        {
                            ResetTransientStates();
                            Hide();
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private Avalonia.Platform.Screen? ResolveTargetScreen()
    {
        var cursor = _foregroundWindowService?.TryGetCursorScreenPosition();
        if (cursor.HasValue)
        {
            var cursorScreen = Screens.ScreenFromPoint(new PixelPoint(cursor.Value.X, cursor.Value.Y));
            if (cursorScreen is not null)
            {
                return cursorScreen;
            }
        }

        return Screens.ScreenFromWindow(this) ?? Screens.Primary;
    }

    private void PositionNearTrayAndUpdateSubmenuSide()
    {
        var screen = ResolveTargetScreen();
        if (screen is null) return;

        var scale = screen.Scaling;
        var screenBox = ToPixelRectBox(screen.Bounds);
        var workBox = ToPixelRectBox(screen.WorkingArea);
        var cursor = _foregroundWindowService?.TryGetCursorScreenPosition();
        var estHeightDip = Bounds.Height > 10 ? Bounds.Height : _lastMeasuredHeightDip;
        var pw = (int)Math.Round(CollapsedWidth * scale);
        var ph = (int)Math.Round(estHeightDip * scale);

        var placement = TrayWindowAnchorHelper.ComputeAnchoredPosition(
            screenBox,
            workBox,
            scale,
            cursor,
            pw,
            ph);

        _currentTaskbarEdge = placement.Edge;
        _lastAnchoredHeightPx = ph;
        Position = new PixelPoint(placement.X, placement.Y);

        var expansionPx = (int)Math.Round(SubmenuExpansionWidth * scale);
        var preferredSide = TrayWindowAnchorHelper.ResolvePreferredSubmenuSide(
            placement.X,
            pw,
            expansionPx,
            workBox,
            scale);
        ApplySubmenuSideVisuals(preferredSide);
    }

    private void ReanchorIfHeightChanged()
    {
        if (Bounds.Height <= 10)
        {
            return;
        }

        var screen = ResolveTargetScreen();
        if (screen is null)
        {
            return;
        }

        var scale = screen.Scaling;
        var newHeightPx = (int)Math.Round(Bounds.Height * scale);
        if (_lastAnchoredHeightPx > 0 && Math.Abs(newHeightPx - _lastAnchoredHeightPx) < 2)
        {
            return;
        }

        var previousHeightPx = _lastAnchoredHeightPx > 0
            ? _lastAnchoredHeightPx
            : (int)Math.Round(_lastMeasuredHeightDip * scale);
        _lastMeasuredHeightDip = Bounds.Height;
        _lastAnchoredHeightPx = newHeightPx;

        var workBox = ToPixelRectBox(screen.WorkingArea);
        var widthPx = (int)Math.Round(Width * scale);
        var (newX, newY) = TrayWindowAnchorHelper.ReanchorForHeightChange(
            Position.X,
            Position.Y,
            widthPx,
            previousHeightPx,
            newHeightPx,
            _currentTaskbarEdge,
            workBox,
            scale);

        if (newX != Position.X || newY != Position.Y)
        {
            Position = new PixelPoint(newX, newY);
        }
    }

    private void ApplySubmenuSideVisuals(TraySubmenuSide side)
    {
        _activeSubmenuSide = side;
        if (side == TraySubmenuSide.Left)
        {
            Grid.SetColumn(LanSubmenuPanel, 0);
            LanSubmenuPanel.Margin = new Thickness(0, 0, 10, 0);
            UpdateLanChevronIcon("IconChevronLeft");
        }
        else
        {
            Grid.SetColumn(LanSubmenuPanel, 2);
            LanSubmenuPanel.Margin = new Thickness(10, 0, 0, 0);
            UpdateLanChevronIcon("IconChevronRight");
        }
    }

    private void UpdateLanChevronIcon(string resourceKey)
    {
        if (this.TryFindResource(resourceKey, ActualThemeVariant, out var res) && res is Geometry geo)
        {
            LanChevronIcon.Data = geo;
        }
    }

    private void SetLanSubmenuExpanded(bool expanded, bool reposition)
    {
        var wasExpanded = LanSubmenuPanel.IsVisible;
        if (expanded && !wasExpanded && reposition)
        {
            var screenForSide = ResolveTargetScreen();
            if (screenForSide is not null)
            {
                var sideScale = screenForSide.Scaling;
                var preferredSide = TrayWindowAnchorHelper.ResolvePreferredSubmenuSide(
                    Position.X,
                    (int)Math.Round(CollapsedWidth * sideScale),
                    (int)Math.Round(SubmenuExpansionWidth * sideScale),
                    ToPixelRectBox(screenForSide.WorkingArea),
                    sideScale);
                ApplySubmenuSideVisuals(preferredSide);
            }
        }

        LanSubmenuPanel.IsVisible = expanded;
        if (expanded)
        {
            LanPeersToggleButton.Classes.Add("active");
        }
        else
        {
            LanPeersToggleButton.Classes.Remove("active");
        }

        Width = expanded ? ExpandedWidth : CollapsedWidth;

        if (!reposition || wasExpanded == expanded)
        {
            return;
        }

        var screen = ResolveTargetScreen();
        if (screen is null)
        {
            return;
        }

        var scale = screen.Scaling;
        var collapsedPx = (int)Math.Round(CollapsedWidth * scale);
        var expandedPx = (int)Math.Round(ExpandedWidth * scale);
        var heightPx = (int)Math.Round((Bounds.Height > 10 ? Bounds.Height : _lastMeasuredHeightDip) * scale);

        var (newX, newY) = TrayWindowAnchorHelper.ComputeSubmenuTogglePosition(
            Position.X,
            Position.Y,
            collapsedPx,
            expandedPx,
            heightPx,
            expanded,
            _activeSubmenuSide,
            ToPixelRectBox(screen.WorkingArea),
            scale);

        Position = new PixelPoint(newX, newY);
    }

    private static PixelRectBox ToPixelRectBox(PixelRect rect)
        => new(rect.X, rect.Y, rect.Width, rect.Height);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            CancelAutoHide();
            Hide();
            return;
        }

        CancelAutoHide();
        base.OnClosing(e);
    }

    private void OnOpenQuickPasteClicked(object? sender, RoutedEventArgs e)
    {
        CancelAutoHide();
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.RequestOpenQuickPasteWindowCommand.Execute(null);
    }

    private void OnOpenWorkbenchClicked(object? sender, RoutedEventArgs e)
    {
        CancelAutoHide();
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.RequestOpenWorkbenchWindowCommand.Execute(null);
    }

    private async void OnPasteLatestPlainClicked(object? sender, RoutedEventArgs e)
    {
        var targetHwnd = _capturedTargetWindowHandle != nint.Zero
            ? _capturedTargetWindowHandle
            : (_foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero);
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        if (targetHwnd != nint.Zero)
        {
            CancelAutoHide();
            Hide();
            await vm.ExecuteLatestPlainTextAsync(allowAutoPaste: true, explicitTargetHwnd: targetHwnd);
            return;
        }

        // No external target window detected: copy as plain text and surface visible inline feedback
        var ok = await vm.ExecuteLatestPlainTextAsync(allowAutoPaste: false);
        vm.ShowTrayFeedback(
            ok ? "✓ 已以纯文本复制最新剪辑（未检测到外部目标窗，请 Ctrl+V 粘贴）" : "剪贴板历史为空或写入失败",
            isError: !ok);
        if (ok)
        {
            ScheduleAutoHideAfterFeedback();
        }
    }

    private void OnToggleLanSubmenuClicked(object? sender, RoutedEventArgs e)
    {
        SetLanSubmenuExpanded(!LanSubmenuPanel.IsVisible, reposition: true);
    }

    private async void OnSendToPeerFromTrayClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: LanPeer peer } || DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        CancelAutoHide();
        vm.ShowTrayFeedback($"正在加密发送最新剪辑至 {peer.DeviceName}...", isError: false);
        var (ok, message) = await vm.SendLatestClipToLanPeerWithResultAsync(peer);
        vm.ShowTrayFeedback(message, isError: !ok);
        if (ok)
        {
            ScheduleAutoHideAfterFeedback();
        }
    }

    private async void OnBroadcastAllClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        CancelAutoHide();
        vm.ShowTrayFeedback("正在向已配对局域网设备加密广播...", isError: false);
        var (ok, message) = await vm.BroadcastLatestClipWithResultAsync();
        vm.ShowTrayFeedback(message, isError: !ok);
        if (ok)
        {
            ScheduleAutoHideAfterFeedback();
        }
    }

    private void OnOpenLanSettingsClicked(object? sender, RoutedEventArgs e)
    {
        CancelAutoHide();
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.RequestOpenSettingsWindowCommand.Execute("lan");
    }

    private void OnOpenSettingsClicked(object? sender, RoutedEventArgs e)
    {
        CancelAutoHide();
        Hide();
        if (DataContext is MainWindowViewModel vm)
        {
            var tab = vm.HasAnyHotkeyConflict ? "hotkeys" : "general";
            vm.RequestOpenSettingsWindowCommand.Execute(tab);
        }
    }

    private void OnOpenAboutClicked(object? sender, RoutedEventArgs e)
    {
        CancelAutoHide();
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.RequestOpenAboutCommand.Execute(null);
    }

    private async void OnConfirmClearUnpinnedClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        CancelAutoHide();
        await vm.ClearUnpinnedCommand.ExecuteAsync(null);
        vm.ShowTrayFeedback("✓ 已清空全部非置顶历史记录", isError: false);
        ScheduleAutoHideAfterFeedback(900);
    }

    private void OnExitClicked(object? sender, RoutedEventArgs e)
    {
        CancelAutoHide();
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.ExitApplicationCommand.Execute(null);
    }
}
