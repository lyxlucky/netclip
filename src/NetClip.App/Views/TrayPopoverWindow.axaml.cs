using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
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
    private readonly IForegroundWindowService? _foregroundWindowService;
    private bool _allowClose;

    public TrayPopoverWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) =>
        {
            if (IsVisible)
            {
                LanSubmenuPanel.IsVisible = false;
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
            Hide();
            return;
        }

        LanSubmenuPanel.IsVisible = false;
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

    private void PositionBottomRight()
    {
        var screen = Screens.Primary;
        if (screen is null) return;
        var work = screen.WorkingArea;
        var scale = screen.Scaling;
        var pw = (int)(Width * scale);
        var ph = (int)((Bounds.Height > 10 ? Bounds.Height : 380) * scale);
        var x = work.Right - pw - (int)(12 * scale);
        var y = work.Bottom - ph - (int)(12 * scale);
        Position = new PixelPoint(Math.Max(work.X + 8, x), Math.Max(work.Y + 8, y));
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
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.PasteLatestPlainTextCommand.Execute(null);
    }

    private void OnToggleLanSubmenuClicked(object? sender, RoutedEventArgs e)
    {
        LanSubmenuPanel.IsVisible = !LanSubmenuPanel.IsVisible;
        if (LanSubmenuPanel.IsVisible)
        {
            LanPeersToggleButton.Classes.Add("active");
        }
        else
        {
            LanPeersToggleButton.Classes.Remove("active");
        }
    }

    private void OnSendToPeerFromTrayClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: LanPeer peer } && DataContext is MainWindowViewModel vm)
        {
            Hide();
            vm.SendEntryToLanPeerCommand.Execute(peer);
        }
    }

    private void OnBroadcastAllClicked(object? sender, RoutedEventArgs e)
    {
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.BroadcastLatestClipToAllPeersCommand.Execute(null);
    }

    private void OnOpenSettingsClicked(object? sender, RoutedEventArgs e)
    {
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.RequestOpenSettingsWindowCommand.Execute("general");
    }

    private void OnOpenAboutClicked(object? sender, RoutedEventArgs e)
    {
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.RequestOpenOnboardingCommand.Execute(null);
    }

    private void OnClearUnpinnedClicked(object? sender, RoutedEventArgs e)
    {
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.ClearUnpinnedDirectCommand.Execute(null);
    }

    private void OnExitClicked(object? sender, RoutedEventArgs e)
    {
        Hide();
        if (DataContext is MainWindowViewModel vm) vm.ExitApplicationCommand.Execute(null);
    }
}
