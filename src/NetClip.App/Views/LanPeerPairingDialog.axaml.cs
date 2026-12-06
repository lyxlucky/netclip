using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Models;

namespace NetClip.App.Views;

public partial class LanPeerPairingDialog : Window
{
    public LanPeer? PairedPeer { get; private set; }

    public LanPeerPairingDialog()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnDialogKeyDown, RoutingStrategies.Tunnel);
    }

    public LanPeerPairingDialog(LanPeerPairingViewModel vm) : this()
    {
        DataContext = vm;
        Icon = AppIconFactory.CreateWindowIcon();
        vm.PeerPaired += (_, peer) =>
        {
            PairedPeer = peer;
            Close(peer);
        };
        vm.Cancelled += (_, _) => Close(null);
        Closed += (_, _) => vm.Dispose();
        Opened += async (_, _) =>
        {
            try
            {
                await vm.RescanCommand.ExecuteAsync(null);
            }
            catch
            {
                // Ignore transient UDP scan errors on dialog open
            }
        };
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnDialogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(null);
            e.Handled = true;
        }
    }
}
