using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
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
    private const double ResizeGripSize = 6;
    private readonly IForegroundWindowService? _foregroundWindowService;
    private readonly IDataTransferService? _dataTransferService;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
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
        viewModel.ExportSelectedRequested += async (_, ids) => await HandleExportSelectedAsync(ids);
        viewModel.RelocateBrokenFileRequested += async (_, _) => await HandleRelocateBrokenFileAsync();
    }

    public void AllowFinalClose() => _allowClose = true;

    public void ShowWorkbench()
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.ScreenMode = AppScreenMode.Workbench;
            _ = vm.RefreshAsync();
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
        var handle = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        if (handle != nint.Zero)
        {
            _foregroundWindowService?.BringWindowToFront(handle);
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

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.P)
        {
            vm.TogglePinCommand.Execute(vm.SelectedEntry);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.M)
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

        if (!isEditingText && e.Key == Key.Space && vm.SelectedEntry is { IsImage: true })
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

        if (!isEditingText && e.Key == Key.Enter)
        {
            if (e.KeyModifiers == KeyModifiers.Shift)
            {
                vm.CopyPlainSelectedCommand.Execute(null);
            }
            else
            {
                vm.PasteSelectedCommand.Execute(null);
            }

            e.Handled = true;
        }
    }

    private async Task HandleSaveImageAsAsync(ClipboardEntryViewModel entry)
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
        }
    }

    private async Task HandleExportSelectedAsync(IReadOnlyList<long> ids)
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
                vm.StatusMessage = $"已导出 {count} 条选中剪辑";
                vm.HasStatusMessage = true;
            }
        }
    }

    private async Task HandleRelocateBrokenFileAsync()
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

    private void OnWindowEdgePointerMoved(object? sender, PointerEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            Cursor = Cursor.Default;
            return;
        }

        var edge = HitTestResizeEdge(e.GetPosition(this));
        Cursor = edge switch
        {
            WindowEdge.North or WindowEdge.South => new Cursor(StandardCursorType.SizeNorthSouth),
            WindowEdge.East or WindowEdge.West => new Cursor(StandardCursorType.SizeWestEast),
            WindowEdge.NorthWest or WindowEdge.SouthEast => new Cursor(StandardCursorType.TopLeftCorner),
            WindowEdge.NorthEast or WindowEdge.SouthWest => new Cursor(StandardCursorType.TopRightCorner),
            _ => Cursor.Default
        };
    }

    private void OnWindowEdgePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (WindowState == WindowState.Maximized || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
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

    private WindowEdge? HitTestResizeEdge(Point p)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        var left = p.X <= ResizeGripSize;
        var right = p.X >= w - ResizeGripSize;
        var top = p.Y <= ResizeGripSize;
        var bottom = p.Y >= h - ResizeGripSize;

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
}
