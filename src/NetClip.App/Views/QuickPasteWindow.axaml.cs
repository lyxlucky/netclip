using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;

namespace NetClip.App.Views;

/// <summary>
/// Standalone Floating Quick Paste Popup Window (Screen 01 / 10).
/// </summary>
public partial class QuickPasteWindow : Window
{
    private readonly IForegroundWindowService? _foregroundWindowService;
    private readonly IClipboardHistoryService? _historyService;
    private nint _previousForegroundHwnd;
    private long _lastDeactivatedTickMs;
    private bool _hasCompletedFirstRender;
    private bool _allowClose;
    private bool _isQuickTypographyFlyoutOpen;
    private bool _isMenuFlyoutOpen;

    public nint CapturedTargetWindowHandle => _previousForegroundHwnd;

    public QuickPasteWindow()
    {
        InitializeComponent();
        ListBoxRowRecyclingHelper.EnableRowTemplateRecycling(QuickClipList);
        BorderlessWindowResizeHelper.Attach(this);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, OnWindowPointerWheelChanged, RoutingStrategies.Tunnel);
        QuickClipList.AddHandler(ScrollViewer.ScrollChangedEvent, OnQuickListScrollChanged);
        PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty &&
                args.OldValue is true &&
                args.NewValue is false &&
                !_allowClose &&
                DataContext is MainWindowViewModel vm)
            {
                vm.ClearSearchOnHide();
            }
        };
        Deactivated += OnWindowDeactivated;
    }

    private void OnQuickListScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.Source is not ScrollViewer sv || DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        if (!vm.HasMoreEntries || vm.IsLoadingMore)
        {
            return;
        }

        var remaining = sv.Extent.Height - sv.Viewport.Height - sv.Offset.Y;
        if (sv.Extent.Height > sv.Viewport.Height && remaining <= 120)
        {
            vm.LoadNextPageCommand.Execute(null);
        }
    }

    public QuickPasteWindow(
        MainWindowViewModel viewModel,
        IForegroundWindowService foregroundWindowService,
        IClipboardHistoryService historyService)
        : this()
    {
        _foregroundWindowService = foregroundWindowService;
        _historyService = historyService;
        DataContext = viewModel;
        Icon = AppIconFactory.CreateWindowIcon();
    }

    public void AllowFinalClose() => _allowClose = true;

    public void ToggleFromTray(nint targetWindowHandle, string? targetAppName)
    {
        if (FlickerFreeWindowPresenter.IsCloakRevealPending(this))
        {
            return;
        }

        if (IsVisible)
        {
            PersistQuickPastePositionIfRemembered();
            Hide();
            return;
        }

        if (TrayWindowAnchorHelper.ShouldSuppressToggleAfterDeactivate(
                _lastDeactivatedTickMs,
                Environment.TickCount64,
                TrayWindowAnchorHelper.TrayClickDeactivateDebounceMs))
        {
            return;
        }

        ShowForQuickPaste(targetWindowHandle, targetAppName, triggeredFromTray: true);
    }

    public void ShowForQuickPaste(nint targetWindowHandle, string? targetAppName, bool triggeredFromTray = false)
    {
        _previousForegroundHwnd = targetWindowHandle;
        Task? refreshTask = null;
        if (DataContext is MainWindowViewModel vm)
        {
            vm.ScreenMode = AppScreenMode.QuickPaste;
            vm.TargetAppName = targetAppName ?? string.Empty;
            refreshTask = vm.RefreshIfStaleAsync();
        }

        var wasVisible = IsVisible;
        var targetScale = PositionWindow(targetWindowHandle, triggeredFromTray);

        var isFirstShow = !_hasCompletedFirstRender && !wasVisible;
        if (isFirstShow)
        {
            _hasCompletedFirstRender = true;
            FlickerFreeWindowPresenter.Show(
                this,
                _foregroundWindowService,
                afterShowWhileCloaked: () =>
                {
                    // Verify once at Loaded (still cloaked) if the first show crossed a mixed-DPI monitor boundary
                    if (targetScale.HasValue && RenderScaling > 0.1 && Math.Abs(RenderScaling - targetScale.Value) > 0.01)
                    {
                        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                        {
                            if (IsVisible)
                            {
                                PositionWindow(targetWindowHandle, triggeredFromTray);
                            }
                        }, Avalonia.Threading.DispatcherPriority.Loaded);
                    }
                },
                waitBeforeRenderAsync: refreshTask is null ? null : ct => refreshTask.WaitAsync(ct),
                onRevealed: FocusQuickSearchBox);
            FocusQuickSearchBox();
            return;
        }

        if (!wasVisible)
        {
            Show();

            // Verify once at Loaded if the show crossed a mixed-DPI monitor boundary
            if (targetScale.HasValue && RenderScaling > 0.1 && Math.Abs(RenderScaling - targetScale.Value) > 0.01)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (IsVisible)
                    {
                        PositionWindow(targetWindowHandle, triggeredFromTray);
                    }
                }, Avalonia.Threading.DispatcherPriority.Loaded);
            }
        }

        Activate();
        var handle = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        if (handle != nint.Zero)
        {
            _foregroundWindowService?.BringWindowToFront(handle);
        }

        FocusQuickSearchBox();
    }

    private void FocusQuickSearchBox()
    {
        if (!IsVisible)
        {
            return;
        }

        QuickSearchBox.Focus();
        QuickSearchBox.SelectAll();
    }

    private double? PositionWindow(nint targetHwnd, bool triggeredFromTray)
    {
        var settings = _historyService?.CurrentSettings;
        var primaryScreen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (settings is null || primaryScreen is null) return null;

        var mode = settings.WindowPositionMode;
        var caret = mode == NetClip.Core.Models.WindowPositionMode.AtCaret
            ? _foregroundWindowService?.TryGetCaretScreenPosition(targetHwnd)
            : null;
        var cursor = _foregroundWindowService?.TryGetCursorScreenPosition();
        var targetWindowCenter = triggeredFromTray && targetHwnd != nint.Zero
            ? _foregroundWindowService?.TryGetWindowCenterScreenPosition(targetHwnd)
            : null;

        var targetScreen = primaryScreen;
        if (caret.HasValue)
        {
            targetScreen = Screens.ScreenFromPoint(new PixelPoint(caret.Value.X, caret.Value.Y)) ?? targetScreen;
        }
        else if (targetWindowCenter.HasValue)
        {
            targetScreen = Screens.ScreenFromPoint(new PixelPoint(targetWindowCenter.Value.X, targetWindowCenter.Value.Y)) ?? targetScreen;
        }
        else if (cursor.HasValue)
        {
            targetScreen = Screens.ScreenFromPoint(new PixelPoint(cursor.Value.X, cursor.Value.Y)) ?? targetScreen;
        }

        if (mode == NetClip.Core.Models.WindowPositionMode.RememberLast &&
            settings.SavedQuickPasteX.HasValue && settings.SavedQuickPasteY.HasValue)
        {
            var savedPoint = new PixelPoint(settings.SavedQuickPasteX.Value, settings.SavedQuickPasteY.Value);
            targetScreen = Screens.ScreenFromPoint(savedPoint) ?? targetScreen;
        }

        var work = targetScreen.WorkingArea;
        var scale = targetScreen.Scaling > 0.1 ? targetScreen.Scaling : 1.0;
        var marginPx = (int)Math.Round(8 * scale);

        var desiredW = !double.IsNaN(Width) && Width > 0 ? Width : (Bounds.Width > 1 ? Bounds.Width : 860);
        var desiredH = !double.IsNaN(Height) && Height > 0 ? Height : (Bounds.Height > 1 ? Bounds.Height : 640);
        var fitted = WindowPlacementHelper.ComputeCenteredPlacement(
            work,
            desiredW,
            desiredH,
            MinWidth,
            MinHeight,
            scale,
            allowShrinkToFit: CanResize,
            marginDip: 8);
        if (Math.Abs(desiredW - fitted.WidthDip) > 0.5) Width = fitted.WidthDip;
        if (Math.Abs(desiredH - fitted.HeightDip) > 0.5) Height = fitted.HeightDip;

        var pw = (int)Math.Round(fitted.WidthDip * scale);
        var ph = (int)Math.Round(fitted.HeightDip * scale);

        int x, y;
        if (mode == NetClip.Core.Models.WindowPositionMode.RememberLast &&
            settings.SavedQuickPasteX.HasValue && settings.SavedQuickPasteY.HasValue)
        {
            x = settings.SavedQuickPasteX.Value;
            y = settings.SavedQuickPasteY.Value;
        }
        else if (mode == NetClip.Core.Models.WindowPositionMode.AtCaret && caret.HasValue)
        {
            x = caret.Value.X;
            y = caret.Value.Y + (int)Math.Round(24 * scale);
            if (y + ph > work.Bottom - marginPx)
            {
                var aboveY = caret.Value.Y - ph - (int)Math.Round(8 * scale);
                if (aboveY >= work.Y + marginPx)
                {
                    y = aboveY;
                }
            }
        }
        else if (!triggeredFromTray && mode == NetClip.Core.Models.WindowPositionMode.AtCursor && cursor.HasValue)
        {
            x = cursor.Value.X - pw / 2;
            y = cursor.Value.Y + (int)Math.Round(16 * scale);
            if (y + ph > work.Bottom - marginPx)
            {
                var aboveY = cursor.Value.Y - ph - (int)Math.Round(12 * scale);
                if (aboveY >= work.Y + marginPx)
                {
                    y = aboveY;
                }
            }
        }
        else
        {
            x = work.X + (work.Width - pw) / 2;
            y = work.Y + (work.Height - ph) / 2;
        }

        Position = WindowPlacementHelper.ClampToWorkingArea(x, y, pw, ph, work, marginPx);
        return scale;
    }

    private void PersistQuickPastePositionIfRemembered()
    {
        if (_historyService is null || DataContext is not MainWindowViewModel vm) return;
        var s = _historyService.CurrentSettings;
        if (s.WindowPositionMode != NetClip.Core.Models.WindowPositionMode.RememberLast) return;
        if (s.SavedQuickPasteX == Position.X && s.SavedQuickPasteY == Position.Y) return;
        _ = vm.SaveWindowBoundsAsync(AppScreenMode.QuickPaste, Position.X, Position.Y, Width, Height);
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

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (FlickerFreeWindowPresenter.IsCloakRevealPending(this))
        {
            return;
        }

        if (DataContext is MainWindowViewModel { IsAlwaysOpenLocked: true })
        {
            return;
        }

        if (_isQuickTypographyFlyoutOpen || _isMenuFlyoutOpen || QuickTypographyButton.Flyout?.IsOpen == true)
        {
            return;
        }

        // Only auto-hide when another top-level app gains focus (not our own modal lightbox/editor/flyout)
        if (IsVisible && OwnedWindows.Count == 0)
        {
            _lastDeactivatedTickMs = Environment.TickCount64;
            PersistQuickPastePositionIfRemembered();
            Hide();
        }
    }

    private void OnQuickTypographyFlyoutOpening(object? sender, EventArgs e)
    {
        _isQuickTypographyFlyoutOpen = true;
    }

    private void OnQuickTypographyFlyoutOpened(object? sender, EventArgs e)
    {
        _isQuickTypographyFlyoutOpen = true;
    }

    private void OnQuickTypographyFlyoutClosed(object? sender, EventArgs e)
    {
        _isQuickTypographyFlyoutOpen = false;
    }

    private void OnOpenAppearanceTypographySettingsClicked(object? sender, RoutedEventArgs e)
    {
        QuickTypographyButton.Flyout?.Hide();
        if (DataContext is MainWindowViewModel vm)
        {
            vm.OpenAppearanceTypographySettingsCommand.Execute(null);
        }
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            e.Source is not Button &&
            (e.Source as Visual)?.FindAncestorOfType<Button>() is null)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Hide();

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && vm.SelectedEntry is not null)
        {
            vm.PasteSelectedCommand.Execute(null);
        }
    }

    private void OnRowContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control control || DataContext is not MainWindowViewModel vm) return;
        var entry = control.DataContext as ClipboardEntryViewModel ?? vm.SelectedEntry;
        if (entry is not null) vm.SelectedEntry = entry;
        ClipboardContextMenuFactory.BuildForEntry(vm, entry).Open(control);
        e.Handled = true;
    }

    private void OnMoreVertClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control control || DataContext is not MainWindowViewModel vm) return;
        ClipboardContextMenuFactory.BuildForEntry(vm, vm.SelectedEntry).Open(control);
    }

    private void OnQuickGroupDropdownClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control control || DataContext is not MainWindowViewModel vm) return;
        var flyout = new MenuFlyout();
        flyout.Items.Add(new MenuItem
        {
            Header = Loc.T(LKeys.Workbench_NavAll),
            Command = vm.SelectQuickGroupCommand,
            CommandParameter = null
        });
        if (vm.Groups.Count > 0) flyout.Items.Add(new Separator());
        foreach (var group in vm.Groups)
        {
            flyout.Items.Add(new MenuItem
            {
                Header = $"{group.Name} ({group.EntryCount})",
                Command = vm.SelectQuickGroupCommand,
                CommandParameter = group
            });
        }

        _isMenuFlyoutOpen = true;
        flyout.Closed += (_, _) => _isMenuFlyoutOpen = false;
        flyout.ShowAt(control);
    }

    private void OnFooterAssignGroupClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control control || DataContext is not MainWindowViewModel vm) return;
        var flyout = new MenuFlyout();
        foreach (var group in vm.Groups)
        {
            flyout.Items.Add(new MenuItem
            {
                Header = group.Name,
                Command = vm.AssignCheckedToGroupCommand,
                CommandParameter = group
            });
        }

        flyout.Items.Add(new Separator());
        flyout.Items.Add(new MenuItem
        {
            Header = Loc.T(LKeys.ContextMenu_RemoveFromGroup),
            Command = vm.AssignCheckedToGroupCommand,
            CommandParameter = null
        });
        _isMenuFlyoutOpen = true;
        flyout.Closed += (_, _) => _isMenuFlyoutOpen = false;
        flyout.ShowAt(control);
    }

    private void OnWindowPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        var mods = e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta);
        if (mods == KeyModifiers.Control && Math.Abs(e.Delta.Y) > 0.01)
        {
            vm.AdjustTypographyZoom(e.Delta.Y > 0 ? +1 : -1);
            e.Handled = true;
        }
    }

    internal static bool TryHandleTypographyZoomKey(KeyEventArgs e, MainWindowViewModel vm)
    {
        var nonShiftMods = e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta);
        if (nonShiftMods != KeyModifiers.Control)
        {
            return false;
        }

        if (e.Key is Key.OemPlus or Key.Add)
        {
            vm.AdjustTypographyZoom(+1);
            e.Handled = true;
            return true;
        }

        if (e.Key is Key.OemMinus or Key.Subtract)
        {
            vm.AdjustTypographyZoom(-1);
            e.Handled = true;
            return true;
        }

        if (e.Key is Key.D0 or Key.NumPad0 && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            vm.ResetQuickTypographyZoom();
            e.Handled = true;
            return true;
        }

        return false;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        var isSearchFocused = QuickSearchBox.IsFocused;
        var s = _historyService?.CurrentSettings;

        if (e.Key == Key.Escape)
        {
            if (_isQuickTypographyFlyoutOpen || QuickTypographyButton.Flyout?.IsOpen == true)
            {
                QuickTypographyButton.Flyout?.Hide();
                e.Handled = true;
                return;
            }

            if (!string.IsNullOrEmpty(vm.SearchText))
            {
                vm.ClearSearchInputCommand.Execute(null);
                QuickSearchBox.Focus();
                e.Handled = true;
                return;
            }

            PersistQuickPastePositionIfRemembered();
            Hide();
            e.Handled = true;
            return;
        }

        if (TryHandleTypographyZoomKey(e, vm))
        {
            return;
        }

        if (e.Key == Key.Down)
        {
            vm.MoveSelection(+1);
            ScrollSelectedEntryIntoView(vm);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up)
        {
            vm.MoveSelection(-1);
            ScrollSelectedEntryIntoView(vm);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.PageDown)
        {
            vm.MoveSelection(+6);
            ScrollSelectedEntryIntoView(vm);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.PageUp)
        {
            vm.MoveSelection(-6);
            ScrollSelectedEntryIntoView(vm);
            e.Handled = true;
            return;
        }

        if (InWindowShortcutMatcher.Matches(e, s?.InWindowPlainPasteShortcut, Key.Enter, KeyModifiers.Shift))
        {
            vm.CopyPlainSelectedCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            vm.PasteSelectedCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F3)
        {
            if (vm.SelectedEntry is { IsImage: true })
            {
                vm.RequestOpenLightboxCommand.Execute(vm.SelectedEntry);
            }
            else
            {
                vm.ToggleQuickPreviewStripCommand.Execute(null);
            }

            e.Handled = true;
            return;
        }

        if (!isSearchFocused &&
            InWindowShortcutMatcher.Matches(e, s?.InWindowLightboxShortcut, Key.Space, KeyModifiers.None) &&
            vm.SelectedEntry is { IsImage: true })
        {
            vm.RequestOpenLightboxCommand.Execute(vm.SelectedEntry);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.R)
        {
            vm.ToggleRegexSearchCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.C)
        {
            vm.ToggleCaseSensitiveSearchCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if ((e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.T) ||
            (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Space))
        {
            vm.ToggleAlwaysOpenLockCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.E)
        {
            vm.RequestEditClipModalCommand.Execute(vm.SelectedEntry);
            e.Handled = true;
            return;
        }

        if (InWindowShortcutMatcher.Matches(e, s?.InWindowPinShortcut, Key.P, KeyModifiers.Control))
        {
            vm.TogglePinCommand.Execute(vm.SelectedEntry);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.OemComma)
        {
            vm.RequestOpenSettingsWindowCommand.Execute("general");
            e.Handled = true;
            return;
        }

        if (InWindowShortcutMatcher.Matches(e, s?.InWindowMergePasteShortcut, Key.M, KeyModifiers.Control))
        {
            vm.MergePasteCheckedCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Z &&
            vm.HasUndoableDeletion &&
            (!isSearchFocused || string.IsNullOrEmpty(vm.SearchText)))
        {
            vm.UndoLastDeletionCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (!isSearchFocused && e.Key == Key.Delete)
        {
            vm.DeleteEntryCommand.Execute(vm.SelectedEntry);
            e.Handled = true;
            return;
        }

        // Configured quick-paste modifier + 1..9 (e.g. Ctrl/Alt/Ctrl+Alt) or single-digit 1..9 (when search box unfocused & enabled)
        if (InWindowShortcutMatcher.MatchesQuickPasteDigit(
                e.Key,
                e.KeyModifiers,
                s?.InWindowQuickPasteRange,
                s?.SingleDigitQuickPaste ?? true,
                isSearchFocused,
                out var digit))
        {
            _ = vm.QuickPasteByIndexAsync(digit, allowAutoPaste: true);
            e.Handled = true;
        }
    }

    private void ScrollSelectedEntryIntoView(MainWindowViewModel vm)
    {
        if (vm.SelectedEntry is not null)
        {
            QuickClipList.ScrollIntoView(vm.SelectedEntry);
        }
    }
}
