using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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
    private bool _allowClose;

    public nint CapturedTargetWindowHandle => _capturedTargetWindowHandle;

    public TrayPopoverWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPopoverKeyDown, RoutingStrategies.Tunnel);
        Deactivated += (_, _) =>
        {
            if (IsVisible)
            {
                ResetTransientStates();
                Hide();
            }
        };
    }

    private void OnPopoverKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (DataContext is MainWindowViewModel { IsConfirmingClearHistory: true } vm)
            {
                vm.CancelClearUnpinnedCommand.Execute(null);
                e.Handled = true;
                return;
            }

            ResetTransientStates();
            Hide();
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Down or Key.Up)
        {
            MoveMenuFocus(e.Key == Key.Down ? 1 : -1);
            e.Handled = true;
        }
    }

    private void MoveMenuFocus(int delta)
    {
        var buttons = this.GetVisualDescendants()
            .OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.Focusable)
            .ToList();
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

    private void ResetTransientStates()
    {
        SetLanSubmenuExpanded(false, reposition: false);
        if (DataContext is MainWindowViewModel { IsConfirmingClearHistory: true } vm)
        {
            vm.CancelClearUnpinnedCommand.Execute(null);
        }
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
            ResetTransientStates();
            Hide();
            return;
        }

        ResetTransientStates();
        _capturedTargetWindowHandle = _foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero;
        if (DataContext is MainWindowViewModel vm)
        {
            _ = vm.RefreshAsync();
            _ = vm.RefreshLanPeersAsync();
        }

        Show();
        PositionBottomRight();
        Activate();
        var handle = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        if (handle != nint.Zero)
        {
            _foregroundWindowService?.BringWindowToFront(handle);
        }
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

    private void PositionBottomRight()
    {
        var screen = ResolveTargetScreen();
        if (screen is null) return;
        var work = screen.WorkingArea;
        var scale = screen.Scaling;
        var pw = (int)Math.Round(Width * scale);
        var ph = (int)Math.Round((Bounds.Height > 10 ? Bounds.Height : 380) * scale);
        var x = work.Right - pw - (int)Math.Round(12 * scale);
        var y = work.Bottom - ph - (int)Math.Round(12 * scale);
        Position = new PixelPoint(Math.Max(work.X + 8, x), Math.Max(work.Y + 8, y));
    }

    private void SetLanSubmenuExpanded(bool expanded, bool reposition)
    {
        var wasExpanded = LanSubmenuPanel.IsVisible;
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
        var scale = screen?.Scaling ?? 1.0;
        var deltaPx = (int)Math.Round(SubmenuExpansionWidth * scale);
        var newX = expanded ? Position.X - deltaPx : Position.X + deltaPx;
        if (screen is not null)
        {
            var work = screen.WorkingArea;
            var maxX = Math.Max(work.X + 8, work.Right - (int)Math.Round(Width * scale) - (int)Math.Round(8 * scale));
            newX = Math.Clamp(newX, work.X + 8, maxX);
        }

        Position = new PixelPoint(newX, Position.Y);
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

    private void OnOpenQuickPasteClicked(object? sender, RoutedEventArgs e)
    {
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.RequestOpenQuickPasteWindowCommand.Execute(null);
    }

    private void OnOpenWorkbenchClicked(object? sender, RoutedEventArgs e)
    {
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.RequestOpenWorkbenchWindowCommand.Execute(null);
    }

    private void OnPasteLatestPlainClicked(object? sender, RoutedEventArgs e)
    {
        var targetHwnd = _capturedTargetWindowHandle != nint.Zero
            ? _capturedTargetWindowHandle
            : (_foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero);
        Hide();
        if (DataContext is MainWindowViewModel vm)
        {
            _ = vm.ExecuteLatestPlainTextAsync(
                allowAutoPaste: targetHwnd != nint.Zero,
                explicitTargetHwnd: targetHwnd != nint.Zero ? targetHwnd : null);
        }
    }

    private void OnToggleLanSubmenuClicked(object? sender, RoutedEventArgs e)
    {
        SetLanSubmenuExpanded(!LanSubmenuPanel.IsVisible, reposition: true);
    }

    private void OnSendToPeerFromTrayClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: LanPeer peer } && DataContext is MainWindowViewModel vm)
        {
            Hide();
            vm.SendLatestClipToLanPeerCommand.Execute(peer);
        }
    }

    private void OnBroadcastAllClicked(object? sender, RoutedEventArgs e)
    {
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.BroadcastLatestClipToAllPeersCommand.Execute(null);
    }

    private void OnOpenLanSettingsClicked(object? sender, RoutedEventArgs e)
    {
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.RequestOpenSettingsWindowCommand.Execute("lan");
    }

    private void OnOpenSettingsClicked(object? sender, RoutedEventArgs e)
    {
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.RequestOpenSettingsWindowCommand.Execute("general");
    }

    private void OnOpenAboutClicked(object? sender, RoutedEventArgs e)
    {
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.RequestOpenAboutCommand.Execute(null);
    }

    private void OnConfirmClearUnpinnedClicked(object? sender, RoutedEventArgs e)
    {
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.ClearUnpinnedCommand.Execute(null);
    }

    private void OnExitClicked(object? sender, RoutedEventArgs e)
    {
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.ExitApplicationCommand.Execute(null);
    }
}
