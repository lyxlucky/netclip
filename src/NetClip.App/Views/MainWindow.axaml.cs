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
    private const double CompactWidth = 500;
    private const double ExpandedWidth = 890;

    private readonly MainWindowViewModel _viewModel;
    private readonly IForegroundWindowService _foregroundWindowService;
    private nint _previousForegroundHwnd;
    private bool _suppressAutoHide;
    private bool _isSettingsMenuOpen;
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
        _viewModel.EditModeEntered += OnEditModeEntered;

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Deactivated += OnWindowDeactivated;
        Closing += OnWindowClosing;
    }

    public void SetSuppressAutoHide(bool suppress)
    {
        _suppressAutoHide = suppress;
    }

    public void ForceCloseForShutdown()
    {
        _allowClose = true;
        Close();
    }

    public void ToggleFloatingPanel(nint capturedForegroundHwnd = 0)
    {
        if (IsVisible)
        {
            HidePanel();
            return;
        }

        ShowFloatingPanel(capturedForegroundHwnd);
    }

    public void ShowFloatingPanel(nint capturedForegroundHwnd = 0)
    {
        _previousForegroundHwnd = capturedForegroundHwnd != 0
            ? capturedForegroundHwnd
            : _foregroundWindowService.CaptureForegroundWindow();

        _viewModel.TargetAppName = _foregroundWindowService.GetForegroundProcessName() ?? string.Empty;
        _lastShownAtUtc = DateTimeOffset.UtcNow;
        WindowState = WindowState.Normal;
        PositionOnScreen();
        Show();
        Activate();
        Topmost = true;

        _ = _viewModel.RefreshAsync();

        Dispatcher.UIThread.Post(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    public void HidePanel()
    {
        if (IsVisible)
        {
            Hide();
        }
    }

    private void PositionOnScreen()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null)
        {
            return;
        }

        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var pixelWidth = (int)(Width * scale);
        var pixelHeight = (int)(Height * scale);

        var x = area.X + Math.Max(16, (area.Width - pixelWidth) / 2);
        var y = area.Y + Math.Max(24, (area.Height - pixelHeight) / 3);
        Position = new PixelPoint(x, y);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsPreviewOpen))
        {
            Dispatcher.UIThread.Post(() =>
            {
                Width = _viewModel.IsPreviewOpen ? ExpandedWidth : CompactWidth;
            });
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.SelectedEntry) && _viewModel.SelectedEntry is not null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                HistoryListBox.ScrollIntoView(_viewModel.SelectedEntry);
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
                // Ignore transient OS input injection failures
            }
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_suppressAutoHide || _isSettingsMenuOpen || _viewModel.IsEditing)
        {
            return;
        }

        // Guard against spurious Deactivated events fired immediately during Show()/Activate()
        if ((DateTimeOffset.UtcNow - _lastShownAtUtc).TotalMilliseconds < 450)
        {
            return;
        }

        HidePanel();
    }

    private void OnEditModeEntered(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_viewModel.IsEditingTextEntry)
            {
                TextEditorBox.Focus();
                TextEditorBox.CaretIndex = TextEditorBox.Text?.Length ?? 0;
            }
            else if (_viewModel.IsEditingLabelEntry)
            {
                LabelEditorBox.Focus();
                LabelEditorBox.SelectAll();
            }
        }, DispatcherPriority.Input);
    }

    private void OnSettingsMenuOpening(object? sender, EventArgs e)
    {
        _isSettingsMenuOpen = true;
    }

    private void OnSettingsMenuClosed(object? sender, EventArgs e)
    {
        _isSettingsMenuOpen = false;
        _lastShownAtUtc = DateTimeOffset.UtcNow;
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            HidePanel();
        }
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    private async void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_viewModel.SelectedEntry is not null)
        {
            await _viewModel.ActivateEntryAsync(_viewModel.SelectedEntry, allowAutoPaste: true);
        }
    }

    private async void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // When editing an entry, keep normal text-editing keys intact and handle only Esc / Ctrl+S / Ctrl+Enter
        if (_viewModel.IsEditing)
        {
            if (e.Key == Key.Escape)
            {
                _viewModel.CancelEditCommand.Execute(null);
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.S)
            {
                await _viewModel.SaveEditCommand.ExecuteAsync(null);
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.Enter)
            {
                await _viewModel.SaveAndPasteEditCommand.ExecuteAsync(null);
                e.Handled = true;
            }

            return;
        }

        switch (e.Key)
        {
            case Key.F2:
                _viewModel.BeginEditCommand.Execute(_viewModel.SelectedEntry);
                e.Handled = true;
                return;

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

            case Key.Delete when !SearchBox.IsFocused || string.IsNullOrEmpty(_viewModel.SearchText):
                await _viewModel.DeleteEntryCommand.ExecuteAsync(_viewModel.SelectedEntry);
                e.Handled = true;
                return;

            case Key.Space when !SearchBox.IsFocused:
                _viewModel.TogglePreviewCommand.Execute(null);
                e.Handled = true;
                return;
        }

        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.F:
                    SearchBox.Focus();
                    SearchBox.SelectAll();
                    e.Handled = true;
                    return;

                case Key.E:
                    _viewModel.BeginEditCommand.Execute(_viewModel.SelectedEntry);
                    e.Handled = true;
                    return;

                case Key.P:
                    await _viewModel.TogglePinCommand.ExecuteAsync(_viewModel.SelectedEntry);
                    e.Handled = true;
                    return;

                case Key.Right:
                    _viewModel.TogglePreviewCommand.Execute(null);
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
