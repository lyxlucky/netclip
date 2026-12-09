using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;

namespace NetClip.App.Views;

/// <summary>
/// Fluent System Tray Popover Menu with independent-Popup cascading LAN Peers submenu (Screen 07 / 15).
/// Main popover keeps a constant 344px width (320px card + 12px uniform shadow/gap buffer) so toggling
/// the LAN submenu never resizes or flickers the DXGI transparent swap chain.
/// </summary>
public partial class TrayPopoverWindow : Window
{
    private const double FixedPopoverWidth = 344; // 320px card + 24px horizontal shadow buffer
    private const int WindowEdgeMarginDip = 0; // outer 12px Grid margin provides the exact 12 DIP visible gap
    private const double SubmenuExpansionWidth = 270; // 260px submenu + 10px gap
    private const double SubmenuLeftHorizontalOffset = -4; // aligns 12px popup shadow margin + 6px item margin to 10px visible gap
    private const double SubmenuRightHorizontalOffset = 4;

    private readonly IForegroundWindowService? _foregroundWindowService;
    private readonly DispatcherTimer _countdownTimer;
    private readonly TranslateTransform _primaryCardTranslate = new();
    private readonly TranslateTransform _lanSubmenuTranslate = new();
    private nint _capturedTargetWindowHandle;
    private long _lastDeactivatedTickMs;
    private double _lastMeasuredHeightDip = TrayWindowAnchorHelper.DefaultEstimatedPopoverHeightDip;
    private int _lastAnchoredHeightPx;
    private TaskbarEdge _currentTaskbarEdge = TaskbarEdge.Bottom;
    private TraySubmenuSide _activeSubmenuSide = TraySubmenuSide.Left;
    private ScreenPoint? _anchorCursorPosition;
    private PixelRectBox? _anchoredScreenBounds;
    private PixelRectBox? _anchoredWorkingArea;
    private double _anchoredScaling = 1.0;
    private bool _isOpening;
    private bool _hasCompletedFirstShow;
    private CancellationTokenSource? _autoHideCts;
    private WindowBase? _hookedSubmenuTopLevel;
    private bool _isTimedPauseFlyoutOpen;
    private bool _isSubmenuActionRunning;
    private bool _allowClose;

    public nint CapturedTargetWindowHandle => _capturedTargetWindowHandle;

    public TrayPopoverWindow()
    {
        InitializeComponent();
        PrimaryMenuCard.RenderTransform = _primaryCardTranslate;
        LanSubmenuPanel.RenderTransform = _lanSubmenuTranslate;

        AddHandler(KeyDownEvent, OnPopoverKeyDown, RoutingStrategies.Tunnel);
        LanSubmenuPanel.AddHandler(KeyDownEvent, OnPopoverKeyDown, RoutingStrategies.Tunnel);

        LanSubmenuPopup.Opened += OnLanSubmenuPopupOpened;

        _countdownTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _countdownTimer.Tick += (_, _) =>
        {
            if (IsVisible && DataContext is TrayPopoverViewModel vm)
            {
                vm.RefreshCountdownTick();
            }
        };

        PropertyChanged += (_, args) =>
        {
            if ((args.Property == BoundsProperty || args.Property == ClientSizeProperty) &&
                IsVisible &&
                !_isOpening)
            {
                ReanchorToCurrentAnchor(force: false);
            }
        };

        Deactivated += (_, _) =>
        {
            if (!IsVisible || _isTimedPauseFlyoutOpen || _isOpening || FlickerFreeWindowPresenter.IsCloakRevealPending(this))
            {
                return;
            }

            if (LanSubmenuPopup.IsOpen)
            {
                // Defer 1 input tick so focus moving into the independent LAN Popup HWND does not prematurely dismiss us
                Dispatcher.UIThread.Post(DismissIfNeitherWindowIsActive, DispatcherPriority.Input);
                return;
            }

            _lastDeactivatedTickMs = Environment.TickCount64;
            HidePopoverCleanly();
        };
    }

    public TrayPopoverWindow(TrayPopoverViewModel viewModel, IForegroundWindowService foregroundWindowService)
        : this()
    {
        _foregroundWindowService = foregroundWindowService;
        DataContext = viewModel;
        Icon = AppIconFactory.CreateWindowIcon();
    }

    public void AllowFinalClose() => _allowClose = true;

    public void ToggleNearTray()
    {
        if (FlickerFreeWindowPresenter.IsCloakRevealPending(this))
        {
            return;
        }

        if (IsVisible)
        {
            HidePopoverCleanly();
            return;
        }

        // Prevent the classic Windows tray race: Deactivated hides the popover right before TrayIcon.Clicked fires
        if (TrayWindowAnchorHelper.ShouldSuppressToggleAfterDeactivate(
                _lastDeactivatedTickMs,
                Environment.TickCount64,
                TrayWindowAnchorHelper.TrayClickDeactivateDebounceMs))
        {
            return;
        }

        CancelAutoHide();
        ResetTransientStates();
        _capturedTargetWindowHandle = _foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero;

        Task? refreshTask = null;
        if (DataContext is TrayPopoverViewModel vm)
        {
            vm.ClearTrayFeedback();
            vm.RefreshCountdownTick();
            refreshTask = vm.RefreshAsync();
            _ = vm.RefreshLanPeersAsync();
        }

        // Pre-position BEFORE Show() using last measured height to eliminate first-open jump
        PositionNearTrayAndUpdateSubmenuSide();

        var animationsEnabled = _foregroundWindowService?.IsAnimationsEnabled() ?? true;
        PrepareCardEntranceAnimation(animationsEnabled);

        if (!_hasCompletedFirstShow)
        {
            // Keep HWND cloaked via FlickerFreeWindowPresenter across first Show(), post-SizeToContent
            // layout/re-anchoring, initial UI render, and GPU composition commit so neither transient
            // CW_USEDEFAULT geometry nor an unpainted surface is ever exposed.
            _isOpening = true;
            try
            {
                FlickerFreeWindowPresenter.Show(
                    this,
                    _foregroundWindowService,
                    afterShowWhileCloaked: () =>
                    {
                        _hasCompletedFirstShow = true;
                        UpdateLayout();
                        ReanchorToCurrentAnchor(force: true);
                    },
                    waitBeforeRenderAsync: refreshTask is null ? null : ct => refreshTask.WaitAsync(ct),
                    onRevealed: () =>
                    {
                        if (!IsVisible)
                        {
                            return;
                        }

                        _countdownTimer.Start();
                        if (animationsEnabled)
                        {
                            PlayCardEntranceAnimation();
                        }

                        OpenQuickPasteButton.Focus();
                    });
            }
            finally
            {
                _isOpening = false;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (IsVisible && !_isOpening)
                {
                    ReanchorToCurrentAnchor(force: false);
                }
            }, DispatcherPriority.Loaded);
            return;
        }

        _isOpening = true;
        try
        {
            Show();
            UpdateLayout();
            ReanchorToCurrentAnchor(force: true);
        }
        finally
        {
            _isOpening = false;
        }

        Activate();
        var handle = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        if (handle != nint.Zero)
        {
            _foregroundWindowService?.BringWindowToFront(handle);
        }

        _countdownTimer.Start();
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && !_isOpening)
            {
                ReanchorToCurrentAnchor(force: false);
            }
        }, DispatcherPriority.Loaded);
        if (animationsEnabled)
        {
            Dispatcher.UIThread.Post(PlayCardEntranceAnimation, DispatcherPriority.Render);
        }

        OpenQuickPasteButton.Focus();
    }

    private void OnLanSubmenuPopupOpened(object? sender, EventArgs e)
    {
        if (TopLevel.GetTopLevel(LanSubmenuPanel) is WindowBase popupWindow &&
            !ReferenceEquals(_hookedSubmenuTopLevel, popupWindow))
        {
            if (_hookedSubmenuTopLevel is not null)
            {
                _hookedSubmenuTopLevel.Deactivated -= OnSubmenuPopupDeactivated;
            }

            _hookedSubmenuTopLevel = popupWindow;
            _hookedSubmenuTopLevel.Deactivated += OnSubmenuPopupDeactivated;
        }
    }

    private void OnSubmenuPopupDeactivated(object? sender, EventArgs e)
    {
        if (!IsVisible || _isTimedPauseFlyoutOpen)
        {
            return;
        }

        Dispatcher.UIThread.Post(DismissIfNeitherWindowIsActive, DispatcherPriority.Input);
    }

    private void DismissIfNeitherWindowIsActive()
    {
        if (!IsVisible || _isTimedPauseFlyoutOpen || _isSubmenuActionRunning)
        {
            return;
        }

        var submenuActive = LanSubmenuPopup.IsOpen &&
                            (LanSubmenuPanel.IsKeyboardFocusWithin ||
                             LanSubmenuPanel.IsPointerOver ||
                             (_hookedSubmenuTopLevel?.IsActive == true));
        if (IsActive || submenuActive)
        {
            return;
        }

        _lastDeactivatedTickMs = Environment.TickCount64;
        HidePopoverCleanly();
    }

    private void PrepareCardEntranceAnimation(bool animationsEnabled)
    {
        if (!animationsEnabled)
        {
            PrimaryMenuCard.Transitions = null;
            _primaryCardTranslate.Transitions = null;
            PrimaryMenuCard.Opacity = 1;
            _primaryCardTranslate.Y = 0;
            return;
        }

        PrimaryMenuCard.Transitions = null;
        _primaryCardTranslate.Transitions = null;
        // Keep full opacity on initial reveal and glide vertically (6 DIP -> 0) so Frame 0 is immediately solid
        PrimaryMenuCard.Opacity = 1;
        _primaryCardTranslate.Y = _currentTaskbarEdge == TaskbarEdge.Top ? -6 : 6;
    }

    private void PlayCardEntranceAnimation()
    {
        if (!IsVisible)
        {
            return;
        }

        var ease = new CubicEaseOut();
        var duration = TimeSpan.FromMilliseconds(150);
        PrimaryMenuCard.Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = duration, Easing = ease }
        };
        _primaryCardTranslate.Transitions = new Transitions
        {
            new DoubleTransition { Property = TranslateTransform.YProperty, Duration = duration, Easing = ease }
        };
        PrimaryMenuCard.Opacity = 1;
        _primaryCardTranslate.Y = 0;
    }

    private void PlaySubmenuEntranceAnimation()
    {
        var animationsEnabled = _foregroundWindowService?.IsAnimationsEnabled() ?? true;
        if (!animationsEnabled)
        {
            LanSubmenuPanel.Transitions = null;
            _lanSubmenuTranslate.Transitions = null;
            LanSubmenuPanel.Opacity = 1;
            _lanSubmenuTranslate.X = 0;
            return;
        }

        LanSubmenuPanel.Transitions = null;
        _lanSubmenuTranslate.Transitions = null;
        LanSubmenuPanel.Opacity = 0;
        _lanSubmenuTranslate.X = _activeSubmenuSide == TraySubmenuSide.Left ? 6 : -6;

        Dispatcher.UIThread.Post(() =>
        {
            if (!LanSubmenuPopup.IsOpen) return;
            var ease = new CubicEaseOut();
            var duration = TimeSpan.FromMilliseconds(140);
            LanSubmenuPanel.Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = duration, Easing = ease }
            };
            _lanSubmenuTranslate.Transitions = new Transitions
            {
                new DoubleTransition { Property = TranslateTransform.XProperty, Duration = duration, Easing = ease }
            };
            LanSubmenuPanel.Opacity = 1;
            _lanSubmenuTranslate.X = 0;
        }, DispatcherPriority.Render);
    }

    private void HidePopoverCleanly()
    {
        _countdownTimer.Stop();
        CancelAutoHide();
        ResetTransientStates();
        Hide();
    }

    private void OnPopoverKeyDown(object? sender, KeyEventArgs e)
    {
        var expandKey = _activeSubmenuSide == TraySubmenuSide.Left ? Key.Left : Key.Right;
        var collapseKey = _activeSubmenuSide == TraySubmenuSide.Left ? Key.Right : Key.Left;

        if (e.Key == Key.Escape)
        {
            if (DataContext is TrayPopoverViewModel { IsConfirmingClearHistory: true } vm)
            {
                vm.CancelClearUnpinnedCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (LanSubmenuPopup.IsOpen)
            {
                SetLanSubmenuExpanded(false);
                LanPeersToggleButton.Focus();
                e.Handled = true;
                return;
            }

            HidePopoverCleanly();
            e.Handled = true;
            return;
        }

        if (e.Key == expandKey && LanPeersToggleButton.IsFocused && !LanSubmenuPopup.IsOpen)
        {
            SetLanSubmenuExpanded(true);
            Dispatcher.UIThread.Post(() => FocusFirstButtonIn(LanSubmenuPanel), DispatcherPriority.Input);
            e.Handled = true;
            return;
        }

        if (e.Key == collapseKey && LanSubmenuPopup.IsOpen && IsFocusInside(LanSubmenuPanel))
        {
            SetLanSubmenuExpanded(false);
            LanPeersToggleButton.Focus();
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Down or Key.Up)
        {
            var container = LanSubmenuPopup.IsOpen && IsFocusInside(LanSubmenuPanel)
                ? (Visual)LanSubmenuPanel
                : PrimaryMenuItemsPanel;
            MoveMenuFocusIn(container, e.Key == Key.Down ? 1 : -1);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Home or Key.End)
        {
            var container = LanSubmenuPopup.IsOpen && IsFocusInside(LanSubmenuPanel)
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
        SetLanSubmenuExpanded(false);
        if (DataContext is TrayPopoverViewModel vm)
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
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!cts.IsCancellationRequested && IsVisible)
                        {
                            HidePopoverCleanly();
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private Avalonia.Platform.Screen? ResolveTargetScreen(ScreenPoint? cursor)
    {
        if (cursor.HasValue)
        {
            var cursorScreen = Screens.ScreenFromPoint(new PixelPoint(cursor.Value.X, cursor.Value.Y));
            if (cursorScreen is not null)
            {
                return cursorScreen;
            }
        }

        return ResolveAnchoredScreen();
    }

    private Avalonia.Platform.Screen? ResolveAnchoredScreen()
        => Screens.ScreenFromWindow(this)
           ?? Screens.ScreenFromPoint(Position)
           ?? Screens.Primary
           ?? Screens.All.FirstOrDefault();

    private PixelRectBox ResolveEffectiveWorkingArea(Avalonia.Platform.Screen screen)
    {
        var screenBox = ToPixelRectBox(screen.Bounds);
        var rawWorkBox = ToPixelRectBox(screen.WorkingArea);
        var taskbarRect = _foregroundWindowService?.TryGetTaskbarScreenBounds();
        PixelRectBox? taskbarBox = taskbarRect is { } tr
            ? new PixelRectBox(tr.X, tr.Y, tr.Width, tr.Height)
            : null;
        return TrayWindowAnchorHelper.AdjustWorkingAreaForAutoHideTaskbar(screenBox, rawWorkBox, taskbarBox);
    }

    private double ResolveRealizedHeightDip()
    {
        if (ClientSize.Height > 10)
        {
            return ClientSize.Height;
        }

        if (Bounds.Height > 10)
        {
            return Bounds.Height;
        }

        return _lastMeasuredHeightDip;
    }

    private void PositionNearTrayAndUpdateSubmenuSide()
    {
        var cursor = _foregroundWindowService?.TryGetCursorScreenPosition();
        _anchorCursorPosition = cursor;

        var screen = ResolveTargetScreen(cursor);
        if (screen is null)
        {
            _anchoredScreenBounds = null;
            _anchoredWorkingArea = null;
            return;
        }

        var scale = screen.Scaling > 0.1 ? screen.Scaling : 1.0;
        var screenBox = ToPixelRectBox(screen.Bounds);
        var workBox = ResolveEffectiveWorkingArea(screen);
        _anchoredScreenBounds = screenBox;
        _anchoredWorkingArea = workBox;
        _anchoredScaling = scale;

        var estHeightDip = _hasCompletedFirstShow
            ? ResolveRealizedHeightDip()
            : _lastMeasuredHeightDip;
        var pw = (int)Math.Round(FixedPopoverWidth * scale);
        var ph = (int)Math.Round(estHeightDip * scale);

        var placement = TrayWindowAnchorHelper.ComputeAnchoredPosition(
            screenBox,
            workBox,
            scale,
            cursor,
            pw,
            ph,
            marginDip: WindowEdgeMarginDip);

        _currentTaskbarEdge = placement.Edge;
        _lastAnchoredHeightPx = ph;
        Position = new PixelPoint(placement.X, placement.Y);

        var expansionPx = (int)Math.Round(SubmenuExpansionWidth * scale);
        var preferredSide = TrayWindowAnchorHelper.ResolvePreferredSubmenuSide(
            placement.X,
            pw,
            expansionPx,
            workBox,
            scale,
            marginDip: WindowEdgeMarginDip);
        ApplySubmenuSideVisuals(preferredSide);
    }

    private void ReanchorToCurrentAnchor(bool force)
    {
        var realizedHeightDip = ResolveRealizedHeightDip();
        if (realizedHeightDip <= 10)
        {
            return;
        }

        PixelRectBox screenBox;
        PixelRectBox workBox;
        double scale;

        if (_anchoredScreenBounds.HasValue && _anchoredWorkingArea.HasValue)
        {
            screenBox = _anchoredScreenBounds.Value;
            workBox = _anchoredWorkingArea.Value;
            scale = _anchoredScaling > 0.1 ? _anchoredScaling : (RenderScaling > 0.1 ? RenderScaling : 1.0);
        }
        else
        {
            var screen = ResolveAnchoredScreen();
            if (screen is null)
            {
                return;
            }

            screenBox = ToPixelRectBox(screen.Bounds);
            workBox = ResolveEffectiveWorkingArea(screen);
            scale = screen.Scaling > 0.1 ? screen.Scaling : 1.0;
            _anchoredScreenBounds = screenBox;
            _anchoredWorkingArea = workBox;
            _anchoredScaling = scale;
        }

        var widthPx = (int)Math.Round(FixedPopoverWidth * scale);
        var newHeightPx = (int)Math.Round(realizedHeightDip * scale);
        var placement = TrayWindowAnchorHelper.ComputeAnchoredPosition(
            screenBox,
            workBox,
            scale,
            _anchorCursorPosition,
            widthPx,
            newHeightPx,
            marginDip: WindowEdgeMarginDip);

        var heightUnchanged = _lastAnchoredHeightPx > 0 && Math.Abs(newHeightPx - _lastAnchoredHeightPx) < 2;
        var positionMatches = Math.Abs(placement.X - Position.X) <= 1 && Math.Abs(placement.Y - Position.Y) <= 1;
        if (!force && heightUnchanged && positionMatches)
        {
            return;
        }

        _lastMeasuredHeightDip = realizedHeightDip;
        _lastAnchoredHeightPx = newHeightPx;
        _currentTaskbarEdge = placement.Edge;

        if (placement.X != Position.X || placement.Y != Position.Y)
        {
            Position = new PixelPoint(placement.X, placement.Y);
        }

        var expansionPx = (int)Math.Round(SubmenuExpansionWidth * scale);
        var preferredSide = TrayWindowAnchorHelper.ResolvePreferredSubmenuSide(
            placement.X,
            widthPx,
            expansionPx,
            workBox,
            scale,
            marginDip: WindowEdgeMarginDip);
        ApplySubmenuSideVisuals(preferredSide);
    }

    private void ApplySubmenuSideVisuals(TraySubmenuSide side)
    {
        _activeSubmenuSide = side;
        if (side == TraySubmenuSide.Left)
        {
            LanSubmenuPopup.Placement = PlacementMode.LeftEdgeAlignedBottom;
            LanSubmenuPopup.HorizontalOffset = SubmenuLeftHorizontalOffset;
            UpdateLanChevronIcon("IconChevronLeft");
        }
        else
        {
            LanSubmenuPopup.Placement = PlacementMode.RightEdgeAlignedBottom;
            LanSubmenuPopup.HorizontalOffset = SubmenuRightHorizontalOffset;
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

    private void SetLanSubmenuExpanded(bool expanded)
    {
        var wasExpanded = LanSubmenuPopup.IsOpen;
        if (expanded && !wasExpanded)
        {
            PixelRectBox? workBoxForSide = _anchoredWorkingArea;
            var sideScale = _anchoredScaling > 0.1 ? _anchoredScaling : 1.0;
            if (!workBoxForSide.HasValue)
            {
                var screenForSide = ResolveAnchoredScreen();
                if (screenForSide is not null)
                {
                    sideScale = screenForSide.Scaling > 0.1 ? screenForSide.Scaling : 1.0;
                    workBoxForSide = ResolveEffectiveWorkingArea(screenForSide);
                }
            }

            if (workBoxForSide.HasValue)
            {
                var preferredSide = TrayWindowAnchorHelper.ResolvePreferredSubmenuSide(
                    Position.X,
                    (int)Math.Round(FixedPopoverWidth * sideScale),
                    (int)Math.Round(SubmenuExpansionWidth * sideScale),
                    workBoxForSide.Value,
                    sideScale,
                    marginDip: WindowEdgeMarginDip);
                ApplySubmenuSideVisuals(preferredSide);
            }
        }

        // Only open/close the independent Popup HWND — main TrayPopoverWindow never changes Width or Position!
        LanSubmenuPopup.IsOpen = expanded;
        if (expanded)
        {
            LanPeersToggleButton.Classes.Add("active");
            if (!wasExpanded)
            {
                PlaySubmenuEntranceAnimation();
            }
        }
        else
        {
            LanPeersToggleButton.Classes.Remove("active");
        }
    }

    private static PixelRectBox ToPixelRectBox(PixelRect rect)
        => new(rect.X, rect.Y, rect.Width, rect.Height);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            HidePopoverCleanly();
            return;
        }

        if (_hookedSubmenuTopLevel is not null)
        {
            _hookedSubmenuTopLevel.Deactivated -= OnSubmenuPopupDeactivated;
            _hookedSubmenuTopLevel = null;
        }

        _countdownTimer.Stop();
        CancelAutoHide();
        base.OnClosing(e);
    }

    private void OnTimedPauseDropdownClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control control || DataContext is not TrayPopoverViewModel vm)
        {
            return;
        }

        var flyout = new MenuFlyout();
        flyout.Items.Add(new MenuItem { Header = Loc.T(LKeys.TrayPopover_Pause5Min), Command = vm.PauseForMinutesCommand, CommandParameter = 5 });
        flyout.Items.Add(new MenuItem { Header = Loc.T(LKeys.TrayPopover_Pause15Min), Command = vm.PauseForMinutesCommand, CommandParameter = 15 });
        flyout.Items.Add(new MenuItem { Header = Loc.T(LKeys.TrayPopover_Pause1Hour), Command = vm.PauseForMinutesCommand, CommandParameter = 60 });
        flyout.Items.Add(new Separator());
        flyout.Items.Add(new MenuItem { Header = Loc.T(LKeys.TrayPopover_PauseIndefinitely), Command = vm.PauseIndefinitelyCommand });

        _isTimedPauseFlyoutOpen = true;
        flyout.Closed += (_, _) => _isTimedPauseFlyoutOpen = false;
        flyout.ShowAt(control);
    }

    private async void OnRecentClipClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TrayRecentClipItem item } || DataContext is not TrayPopoverViewModel vm)
        {
            return;
        }

        await ExecuteRecentClipActionAsync(vm, item, forcePlainText: false);
    }

    private async void OnRecentClipPlainClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TrayRecentClipItem item } || DataContext is not TrayPopoverViewModel vm)
        {
            return;
        }

        await ExecuteRecentClipActionAsync(vm, item, forcePlainText: true);
    }

    private async Task ExecuteRecentClipActionAsync(TrayPopoverViewModel vm, TrayRecentClipItem item, bool forcePlainText)
    {
        var targetHwnd = _capturedTargetWindowHandle != nint.Zero
            ? _capturedTargetWindowHandle
            : (_foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero);

        if (targetHwnd != nint.Zero)
        {
            HidePopoverCleanly();
            await vm.ActivateRecentClipAsync(item, forcePlainText, allowAutoPaste: true, explicitTargetHwnd: targetHwnd);
            return;
        }

        var ok = await vm.ActivateRecentClipAsync(item, forcePlainText, allowAutoPaste: false);
        if (ok)
        {
            vm.ShowTrayFeedback(
                forcePlainText ? Loc.T(LKeys.TrayPopover_CopiedPlainFeedback) : Loc.T(LKeys.TrayPopover_CopiedFeedback),
                isError: false);
            ScheduleAutoHideAfterFeedback();
        }
    }

    private void OnOpenQuickPasteClicked(object? sender, RoutedEventArgs e)
    {
        HidePopoverCleanly();
        if (DataContext is TrayPopoverViewModel vm) vm.RequestOpenQuickPasteWindowCommand.Execute(null);
    }

    private void OnOpenWorkbenchClicked(object? sender, RoutedEventArgs e)
    {
        HidePopoverCleanly();
        if (DataContext is TrayPopoverViewModel vm) vm.RequestOpenWorkbenchWindowCommand.Execute(null);
    }

    private async void OnPasteLatestPlainClicked(object? sender, RoutedEventArgs e)
    {
        var targetHwnd = _capturedTargetWindowHandle != nint.Zero
            ? _capturedTargetWindowHandle
            : (_foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero);
        if (DataContext is not TrayPopoverViewModel vm)
        {
            return;
        }

        if (targetHwnd != nint.Zero)
        {
            HidePopoverCleanly();
            await vm.ExecuteLatestPlainTextAsync(allowAutoPaste: true, explicitTargetHwnd: targetHwnd);
            return;
        }

        var ok = await vm.ExecuteLatestPlainTextAsync(allowAutoPaste: false);
        if (ok)
        {
            vm.ShowTrayFeedback(Loc.T(LKeys.TrayPopover_CopiedLatestPlainFeedback), isError: false);
            ScheduleAutoHideAfterFeedback();
        }
    }

    private void OnToggleLanSubmenuClicked(object? sender, RoutedEventArgs e)
    {
        SetLanSubmenuExpanded(!LanSubmenuPopup.IsOpen);
    }

    private async void OnSendToPeerFromTrayClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: LanPeer peer } || DataContext is not TrayPopoverViewModel vm)
        {
            return;
        }

        _isSubmenuActionRunning = true;
        try
        {
            CancelAutoHide();
            vm.ShowTrayFeedback(Loc.F(LKeys.TrayPopover_SendingToPeer, peer.DeviceName), isError: false);
            var (ok, message) = await vm.SendLatestClipToLanPeerWithResultAsync(peer);
            vm.ShowTrayFeedback(message, isError: !ok);
            if (ok)
            {
                ScheduleAutoHideAfterFeedback();
            }
        }
        finally
        {
            _isSubmenuActionRunning = false;
        }
    }

    private async void OnBroadcastAllClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TrayPopoverViewModel vm)
        {
            return;
        }

        _isSubmenuActionRunning = true;
        try
        {
            CancelAutoHide();
            vm.ShowTrayFeedback(Loc.T(LKeys.TrayPopover_BroadcastingAll), isError: false);
            var (ok, message) = await vm.BroadcastLatestClipWithResultAsync();
            vm.ShowTrayFeedback(message, isError: !ok);
            if (ok)
            {
                ScheduleAutoHideAfterFeedback();
            }
        }
        finally
        {
            _isSubmenuActionRunning = false;
        }
    }

    private void OnOpenLanSettingsClicked(object? sender, RoutedEventArgs e)
    {
        HidePopoverCleanly();
        if (DataContext is TrayPopoverViewModel vm) vm.RequestOpenSettingsWindowCommand.Execute("lan");
    }

    private void OnOpenHotkeyConflictSettingsClicked(object? sender, RoutedEventArgs e)
    {
        HidePopoverCleanly();
        if (DataContext is TrayPopoverViewModel vm) vm.RequestOpenSettingsWindowCommand.Execute("hotkeys");
    }

    private void OnOpenSettingsClicked(object? sender, RoutedEventArgs e)
    {
        HidePopoverCleanly();
        if (DataContext is TrayPopoverViewModel vm)
        {
            var tab = vm.HasAnyHotkeyConflict ? "hotkeys" : "general";
            vm.RequestOpenSettingsWindowCommand.Execute(tab);
        }
    }

    private void OnOpenAboutClicked(object? sender, RoutedEventArgs e)
    {
        HidePopoverCleanly();
        if (DataContext is TrayPopoverViewModel vm) vm.RequestOpenAboutCommand.Execute(null);
    }

    private async void OnConfirmClearUnpinnedClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TrayPopoverViewModel vm)
        {
            return;
        }

        CancelAutoHide();
        await vm.ClearUnpinnedCommand.ExecuteAsync(null);
        ScheduleAutoHideAfterFeedback(900);
    }

    private void OnExitClicked(object? sender, RoutedEventArgs e)
    {
        HidePopoverCleanly();
        if (DataContext is TrayPopoverViewModel vm) vm.ExitApplicationCommand.Execute(null);
    }
}
