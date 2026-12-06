using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.App.Services;

public readonly record struct FittedWindowPlacement(
    double WidthDip,
    double HeightDip,
    PixelPoint Position);

public static class WindowPlacementHelper
{
    public const int ScreenEdgeMarginPx = 12;
    public const int CaretVerticalOffsetPx = 8;
    private const double DefaultFallbackWidthDip = 800;
    private const double DefaultFallbackHeightDip = 520;

    public static PixelPoint ComputeWindowPosition(
        WindowPositionMode mode,
        PixelRect workingArea,
        int pixelWidth,
        int pixelHeight,
        ScreenPoint? caretPoint,
        ScreenPoint? cursorPoint,
        PixelPoint? savedPosition)
    {
        int rawX;
        int rawY;

        switch (mode)
        {
            case WindowPositionMode.AtCaret:
                if (caretPoint.HasValue)
                {
                    rawX = caretPoint.Value.X;
                    rawY = caretPoint.Value.Y + CaretVerticalOffsetPx;
                }
                else if (cursorPoint.HasValue)
                {
                    rawX = cursorPoint.Value.X + 8;
                    rawY = cursorPoint.Value.Y + 12;
                }
                else
                {
                    return ComputeCentered(workingArea, pixelWidth, pixelHeight);
                }
                break;

            case WindowPositionMode.AtCursor:
                if (cursorPoint.HasValue)
                {
                    rawX = cursorPoint.Value.X + 8;
                    rawY = cursorPoint.Value.Y + 12;
                }
                else
                {
                    return ComputeCentered(workingArea, pixelWidth, pixelHeight);
                }
                break;

            case WindowPositionMode.RememberLast:
                if (savedPosition.HasValue)
                {
                    rawX = savedPosition.Value.X;
                    rawY = savedPosition.Value.Y;
                }
                else
                {
                    return ComputeCentered(workingArea, pixelWidth, pixelHeight);
                }
                break;

            default:
                return ComputeCentered(workingArea, pixelWidth, pixelHeight);
        }

        // If placing below caret/cursor overflows bottom edge, flip above the anchor point
        if (mode is WindowPositionMode.AtCaret or WindowPositionMode.AtCursor)
        {
            var anchorY = mode == WindowPositionMode.AtCaret && caretPoint.HasValue
                ? caretPoint.Value.Y
                : cursorPoint?.Y ?? rawY;

            if (rawY + pixelHeight > workingArea.Bottom - ScreenEdgeMarginPx)
            {
                var aboveY = anchorY - pixelHeight - CaretVerticalOffsetPx;
                if (aboveY >= workingArea.Y + ScreenEdgeMarginPx)
                {
                    rawY = aboveY;
                }
            }
        }

        return ClampToWorkingArea(rawX, rawY, pixelWidth, pixelHeight, workingArea);
    }

    public static PixelPoint ComputeCentered(
        PixelRect workingArea,
        int pixelWidth,
        int pixelHeight,
        int marginPx = ScreenEdgeMarginPx)
    {
        var safeW = Math.Max(0, pixelWidth);
        var safeH = Math.Max(0, pixelHeight);
        var x = workingArea.X + (workingArea.Width - safeW) / 2;
        var y = workingArea.Y + (workingArea.Height - safeH) / 2;
        return ClampToWorkingArea(x, y, safeW, safeH, workingArea, marginPx);
    }

    public static PixelPoint ClampToWorkingArea(
        int x,
        int y,
        int pixelWidth,
        int pixelHeight,
        PixelRect area,
        int marginPx = ScreenEdgeMarginPx)
    {
        var safeW = Math.Max(0, pixelWidth);
        var safeH = Math.Max(0, pixelHeight);
        var safeMargin = Math.Max(0, marginPx);

        // Only apply edge margin when the window fits inside WorkingArea with margins;
        // if the window is as large as or larger than WorkingArea, flush-align to area.X/Y
        // so the titlebar can never be pushed above the top edge (negative Y).
        var effectiveMarginX = safeW + safeMargin * 2 <= area.Width ? safeMargin : 0;
        var effectiveMarginY = safeH + safeMargin * 2 <= area.Height ? safeMargin : 0;

        var minX = area.X + effectiveMarginX;
        var maxX = Math.Max(minX, area.Right - safeW - effectiveMarginX);
        var minY = area.Y + effectiveMarginY;
        var maxY = Math.Max(minY, area.Bottom - safeH - effectiveMarginY);

        return new PixelPoint(
            Math.Clamp(x, minX, maxX),
            Math.Clamp(y, minY, maxY));
    }

    /// <summary>
    /// Computes fitted DIP dimensions (shrinking gracefully when a window exceeds a compact or high-DPI
    /// monitor's WorkingArea) and the exact dead-center physical pixel top-left position.
    /// </summary>
    public static FittedWindowPlacement ComputeCenteredPlacement(
        PixelRect workingArea,
        double desiredWidthDip,
        double desiredHeightDip,
        double minWidthDip,
        double minHeightDip,
        double scaling,
        bool allowShrinkToFit = true,
        int marginDip = ScreenEdgeMarginPx)
    {
        var safeScale = scaling > 0.1 ? scaling : 1.0;
        var marginPx = (int)Math.Round(Math.Max(0, marginDip) * safeScale);

        var (effW, effH) = FitDimensionsToWorkingArea(
            workingArea,
            desiredWidthDip,
            desiredHeightDip,
            minWidthDip,
            minHeightDip,
            safeScale,
            allowShrinkToFit,
            marginPx);

        var pixelWidth = (int)Math.Round(effW * safeScale);
        var pixelHeight = (int)Math.Round(effH * safeScale);
        var pos = ComputeCentered(workingArea, pixelWidth, pixelHeight, marginPx);
        return new FittedWindowPlacement(effW, effH, pos);
    }

    /// <summary>
    /// Centers a child dialog over its owner's physical rectangle while guaranteeing the dialog
    /// fits and stays clamped strictly within the owner monitor's WorkingArea.
    /// </summary>
    public static FittedWindowPlacement ComputeCenteredOnOwnerPlacement(
        PixelRect ownerRectPx,
        PixelRect workingArea,
        double desiredWidthDip,
        double desiredHeightDip,
        double minWidthDip,
        double minHeightDip,
        double scaling,
        bool allowShrinkToFit = true,
        int marginDip = ScreenEdgeMarginPx)
    {
        var safeScale = scaling > 0.1 ? scaling : 1.0;
        var marginPx = (int)Math.Round(Math.Max(0, marginDip) * safeScale);

        var (effW, effH) = FitDimensionsToWorkingArea(
            workingArea,
            desiredWidthDip,
            desiredHeightDip,
            minWidthDip,
            minHeightDip,
            safeScale,
            allowShrinkToFit,
            marginPx);

        var pixelWidth = (int)Math.Round(effW * safeScale);
        var pixelHeight = (int)Math.Round(effH * safeScale);

        var rawX = ownerRectPx.X + (ownerRectPx.Width - pixelWidth) / 2;
        var rawY = ownerRectPx.Y + (ownerRectPx.Height - pixelHeight) / 2;
        var clamped = ClampToWorkingArea(rawX, rawY, pixelWidth, pixelHeight, workingArea, marginPx);
        return new FittedWindowPlacement(effW, effH, clamped);
    }

    /// <summary>
    /// Returns true if a window's top header band is reasonably visible and reachable inside
    /// at least one connected monitor's WorkingArea.
    /// </summary>
    public static bool IsWindowVisibleInAnyWorkingArea(
        PixelRect windowRectPx,
        IReadOnlyList<PixelRect> workingAreas,
        int minHorizontalOverlapPx = 80,
        int minTopBandHeightPx = 36)
    {
        if (workingAreas.Count == 0 || windowRectPx.Width <= 0 || windowRectPx.Height <= 0)
        {
            return false;
        }

        var requiredHorizontal = Math.Min(Math.Max(1, minHorizontalOverlapPx), windowRectPx.Width);
        var requiredHeaderBand = Math.Min(Math.Max(1, minTopBandHeightPx), windowRectPx.Height);

        foreach (var area in workingAreas)
        {
            if (area.Width <= 0 || area.Height <= 0)
            {
                continue;
            }

            var overlapLeft = Math.Max(windowRectPx.X, area.X);
            var overlapRight = Math.Min(windowRectPx.Right, area.Right);
            if (overlapRight - overlapLeft < requiredHorizontal)
            {
                continue;
            }

            if (windowRectPx.Y >= area.Y && windowRectPx.Y <= area.Bottom - requiredHeaderBand)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns true if a window's top-right header controls (close/maximize/settings) remain reachable
    /// inside at least one connected monitor's WorkingArea. Detects live resolution shrinkage where the
    /// left side of a window is still on-screen while its right side was pushed off-screen.
    /// </summary>
    public static bool IsWindowControlsCornerReachable(
        PixelRect windowRectPx,
        IReadOnlyList<PixelRect> workingAreas,
        int cornerInsetPx = 24)
    {
        if (workingAreas.Count == 0 || windowRectPx.Width <= 0 || windowRectPx.Height <= 0)
        {
            return false;
        }

        var probeX = Math.Max(windowRectPx.X, windowRectPx.Right - Math.Max(1, cornerInsetPx));
        var probeY = windowRectPx.Y + Math.Min(Math.Max(1, cornerInsetPx), windowRectPx.Height - 1);

        foreach (var area in workingAreas)
        {
            if (area.Width <= 0 || area.Height <= 0)
            {
                continue;
            }

            if (probeX >= area.X && probeX < area.Right &&
                probeY >= area.Y && probeY < area.Bottom)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Evaluates whether an existing window should stay where it is, shrink/clamp back onto its
    /// current screen (e.g. after a live resolution decrease), or re-center on the active monitor
    /// (e.g. after monitor disconnect).
    /// </summary>
    public static FittedWindowPlacement? ComputeRecoveryPlacementIfNeeded(
        PixelRect currentRectPx,
        PixelRect currentScreenWorkingArea,
        double currentScreenScaling,
        PixelRect fallbackTargetWorkingArea,
        double fallbackTargetScaling,
        IReadOnlyList<PixelRect> allWorkingAreas,
        double desiredWidthDip,
        double desiredHeightDip,
        double minWidthDip,
        double minHeightDip,
        bool allowShrinkToFit = true,
        int marginDip = ScreenEdgeMarginPx)
    {
        if (!IsWindowVisibleInAnyWorkingArea(currentRectPx, allWorkingAreas))
        {
            return ComputeCenteredPlacement(
                fallbackTargetWorkingArea,
                desiredWidthDip,
                desiredHeightDip,
                minWidthDip,
                minHeightDip,
                fallbackTargetScaling,
                allowShrinkToFit,
                marginDip);
        }

        var exceedsCurrentWorkArea =
            currentRectPx.Width > currentScreenWorkingArea.Width ||
            currentRectPx.Height > currentScreenWorkingArea.Height;
        var controlsOffScreen = !IsWindowControlsCornerReachable(currentRectPx, allWorkingAreas);

        if (!exceedsCurrentWorkArea && !controlsOffScreen)
        {
            return null;
        }

        var safeScale = currentScreenScaling > 0.1 ? currentScreenScaling : 1.0;
        var marginPx = (int)Math.Round(Math.Max(0, marginDip) * safeScale);
        var (effW, effH) = FitDimensionsToWorkingArea(
            currentScreenWorkingArea,
            desiredWidthDip,
            desiredHeightDip,
            minWidthDip,
            minHeightDip,
            safeScale,
            allowShrinkToFit,
            marginPx);
        var pixelW = (int)Math.Round(effW * safeScale);
        var pixelH = (int)Math.Round(effH * safeScale);
        var clampedPos = ClampToWorkingArea(
            currentRectPx.X,
            currentRectPx.Y,
            pixelW,
            pixelH,
            currentScreenWorkingArea,
            marginPx);
        return new FittedWindowPlacement(effW, effH, clampedPos);
    }

    /// <summary>
    /// Resolves the best target monitor for opening a window:
    /// 1) Visible non-minimized reference window's monitor
    /// 2) External foreground target window's monitor (if provided)
    /// 3) Current mouse cursor monitor
    /// 4) Primary monitor / first available monitor
    /// </summary>
    public static Screen? ResolveTargetScreen(
        Window window,
        Window? referenceWindow = null,
        IForegroundWindowService? foregroundService = null,
        nint fallbackTargetHwnd = 0)
    {
        if (referenceWindow is { IsVisible: true } && referenceWindow.WindowState != WindowState.Minimized)
        {
            var refScreen = window.Screens.ScreenFromWindow(referenceWindow)
                            ?? window.Screens.ScreenFromPoint(referenceWindow.Position);
            if (refScreen is not null)
            {
                return refScreen;
            }
        }

        if (fallbackTargetHwnd != nint.Zero)
        {
            var targetCenter = foregroundService?.TryGetWindowCenterScreenPosition(fallbackTargetHwnd);
            if (targetCenter.HasValue)
            {
                var targetScreen = window.Screens.ScreenFromPoint(new PixelPoint(targetCenter.Value.X, targetCenter.Value.Y));
                if (targetScreen is not null)
                {
                    return targetScreen;
                }
            }
        }

        var cursor = foregroundService?.TryGetCursorScreenPosition();
        if (cursor.HasValue)
        {
            var cursorScreen = window.Screens.ScreenFromPoint(new PixelPoint(cursor.Value.X, cursor.Value.Y));
            if (cursorScreen is not null)
            {
                return cursorScreen;
            }
        }

        return window.Screens.Primary ?? window.Screens.All.FirstOrDefault();
    }

    /// <summary>
    /// Deterministically fits and centers a window on the resolved target monitor BEFORE Show(),
    /// bypassing Avalonia Win32's CW_USEDEFAULT / primary-only CenterScreen / negative-Y overflow quirks,
    /// and verifies final position on Opened (invisibly while cloaked by FlickerFreeWindowPresenter).
    /// </summary>
    public static void PrepareCenteredOnScreen(
        Window window,
        Window? referenceWindow = null,
        IForegroundWindowService? foregroundService = null,
        nint fallbackTargetHwnd = 0,
        int marginDip = ScreenEdgeMarginPx)
    {
        ArgumentNullException.ThrowIfNull(window);

        var screen = ResolveTargetScreen(window, referenceWindow, foregroundService, fallbackTargetHwnd);
        if (screen is null)
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        var (desiredW, desiredH) = ResolveDesiredDipSize(window);
        var placement = ComputeCenteredPlacement(
            screen.WorkingArea,
            desiredW,
            desiredH,
            window.MinWidth,
            window.MinHeight,
            screen.Scaling,
            allowShrinkToFit: window.CanResize && window.SizeToContent == SizeToContent.Manual,
            marginDip: marginDip);

        ApplyFittedSizeIfNeeded(window, placement);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = placement.Position;

        AttachOneShotOpenedRecenter(window, screen, ownerRectPx: null, marginDip: marginDip);
    }

    /// <summary>
    /// Deterministically centers a dialog over its visible owner window (clamped strictly inside the
    /// owner monitor's WorkingArea), falling back to active-monitor screen centering if the owner
    /// is null, hidden, minimized, or maximized.
    /// </summary>
    public static void PrepareCenteredOnOwnerOrScreen(
        Window dialog,
        Window? owner,
        IForegroundWindowService? foregroundService = null,
        int marginDip = ScreenEdgeMarginPx)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        if (owner is null || !owner.IsVisible || owner.WindowState == WindowState.Minimized)
        {
            PrepareCenteredOnScreen(dialog, referenceWindow: null, foregroundService: foregroundService, marginDip: marginDip);
            return;
        }

        if (owner.WindowState == WindowState.Maximized)
        {
            PrepareCenteredOnScreen(dialog, referenceWindow: owner, foregroundService: foregroundService, marginDip: marginDip);
            return;
        }

        var screen = dialog.Screens.ScreenFromWindow(owner)
                     ?? dialog.Screens.ScreenFromPoint(owner.Position)
                     ?? ResolveTargetScreen(dialog, owner, foregroundService);
        if (screen is null)
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            return;
        }

        var ownerRectPx = GetWindowPhysicalRect(owner, screen.Scaling);
        var (desiredW, desiredH) = ResolveDesiredDipSize(dialog);
        var placement = ComputeCenteredOnOwnerPlacement(
            ownerRectPx,
            screen.WorkingArea,
            desiredW,
            desiredH,
            dialog.MinWidth,
            dialog.MinHeight,
            screen.Scaling,
            allowShrinkToFit: dialog.CanResize && dialog.SizeToContent == SizeToContent.Manual,
            marginDip: marginDip);

        ApplyFittedSizeIfNeeded(dialog, placement);
        dialog.WindowStartupLocation = WindowStartupLocation.Manual;
        dialog.Position = placement.Position;

        AttachOneShotOpenedRecenter(dialog, screen, ownerRectPx: ownerRectPx, marginDip: marginDip);
    }

    /// <summary>
    /// Ensures an already-created window (e.g. re-shown from tray after a display topology change)
    /// is still visible on a connected monitor; if off-screen, re-centers it on the active monitor.
    /// </summary>
    public static void EnsureWindowOnScreen(
        Window window,
        IForegroundWindowService? foregroundService = null,
        nint fallbackTargetHwnd = 0,
        int marginDip = ScreenEdgeMarginPx)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window.WindowState != WindowState.Normal)
        {
            return;
        }

        var allScreens = window.Screens.All;
        if (allScreens.Count == 0)
        {
            return;
        }

        var currentScreen = window.Screens.ScreenFromWindow(window)
                            ?? window.Screens.ScreenFromPoint(window.Position)
                            ?? window.Screens.Primary
                            ?? allScreens[0];
        var currentRectPx = GetWindowPhysicalRect(window, currentScreen.Scaling);
        var workingAreas = allScreens.Select(s => s.WorkingArea).ToList();
        var targetScreen = ResolveTargetScreen(window, referenceWindow: null, foregroundService, fallbackTargetHwnd)
                           ?? currentScreen;
        var (desiredW, desiredH) = ResolveDesiredDipSize(window);

        var recovery = ComputeRecoveryPlacementIfNeeded(
            currentRectPx,
            currentScreen.WorkingArea,
            currentScreen.Scaling,
            targetScreen.WorkingArea,
            targetScreen.Scaling,
            workingAreas,
            desiredW,
            desiredH,
            window.MinWidth,
            window.MinHeight,
            allowShrinkToFit: window.CanResize && window.SizeToContent == SizeToContent.Manual,
            marginDip: marginDip);

        if (recovery is null)
        {
            return;
        }

        ApplyFittedSizeIfNeeded(window, recovery.Value);
        window.Position = recovery.Value.Position;
    }

    private static (double WidthDip, double HeightDip) FitDimensionsToWorkingArea(
        PixelRect workingArea,
        double desiredWidthDip,
        double desiredHeightDip,
        double minWidthDip,
        double minHeightDip,
        double safeScale,
        bool allowShrinkToFit,
        int marginPx)
    {
        var effW = IsValidDimension(desiredWidthDip) ? desiredWidthDip : DefaultFallbackWidthDip;
        var effH = IsValidDimension(desiredHeightDip) ? desiredHeightDip : DefaultFallbackHeightDip;
        var safeMinW = IsValidDimension(minWidthDip) ? minWidthDip : 0;
        var safeMinH = IsValidDimension(minHeightDip) ? minHeightDip : 0;

        if (safeMinW > 0) effW = Math.Max(effW, safeMinW);
        if (safeMinH > 0) effH = Math.Max(effH, safeMinH);

        if (allowShrinkToFit && workingArea.Width > 0 && workingArea.Height > 0)
        {
            var availW = Math.Max(0, (workingArea.Width - marginPx * 2) / safeScale);
            var availH = Math.Max(0, (workingArea.Height - marginPx * 2) / safeScale);

            if (availW > 0 && effW > availW)
            {
                effW = Math.Max(safeMinW, availW);
            }

            if (availH > 0 && effH > availH)
            {
                effH = Math.Max(safeMinH, availH);
            }
        }

        return (effW, effH);
    }

    private static void AttachOneShotOpenedRecenter(
        Window window,
        Screen targetScreen,
        PixelRect? ownerRectPx,
        int marginDip)
    {
        void ApplyExactCenter()
        {
            if (window.WindowState != WindowState.Normal)
            {
                return;
            }

            // ClientSize is updated by Avalonia Window.ShowCore (including SizeToContent measurement)
            // before Opened fires, whereas Bounds may still hold the pre-show CW_USEDEFAULT rect.
            var realizedW = window.ClientSize.Width > 1
                ? window.ClientSize.Width
                : (window.Bounds.Width > 1 ? window.Bounds.Width : ResolveDesiredDipSize(window).WidthDip);
            var realizedH = window.ClientSize.Height > 1
                ? window.ClientSize.Height
                : (window.Bounds.Height > 1 ? window.Bounds.Height : ResolveDesiredDipSize(window).HeightDip);

            var workArea = targetScreen.WorkingArea;
            var targetScale = targetScreen.Scaling > 0.1 ? targetScreen.Scaling : 1.0;
            var dpiMismatch = window.RenderScaling > 0.1 && Math.Abs(window.RenderScaling - targetScale) > 0.01;
            var scale = dpiMismatch
                ? targetScale
                : (window.RenderScaling > 0.1 ? window.RenderScaling : targetScale);
            var marginPx = (int)Math.Round(Math.Max(0, marginDip) * scale);
            var pixelW = (int)Math.Round(realizedW * scale);
            var pixelH = (int)Math.Round(realizedH * scale);

            var expectedPos = ownerRectPx.HasValue
                ? ClampToWorkingArea(
                    ownerRectPx.Value.X + (ownerRectPx.Value.Width - pixelW) / 2,
                    ownerRectPx.Value.Y + (ownerRectPx.Value.Height - pixelH) / 2,
                    pixelW,
                    pixelH,
                    workArea,
                    marginPx)
                : ComputeCentered(workArea, pixelW, pixelH, marginPx);

            if (dpiMismatch ||
                Math.Abs(window.Position.X - expectedPos.X) > 1 ||
                Math.Abs(window.Position.Y - expectedPos.Y) > 1)
            {
                window.Position = expectedPos;
            }
        }

        EventHandler? onOpened = null;
        onOpened = (_, _) =>
        {
            window.Opened -= onOpened;
            var targetScale = targetScreen.Scaling > 0.1 ? targetScreen.Scaling : 1.0;
            var hadDpiMismatch = window.RenderScaling > 0.1 && Math.Abs(window.RenderScaling - targetScale) > 0.01;
            ApplyExactCenter();

            // For SizeToContent windows (e.g. AboutDialog) or mixed-DPI cross-monitor transitions,
            // verify once at DispatcherPriority.Loaded (still before FlickerFreeWindowPresenter uncloaks).
            if (window.SizeToContent != SizeToContent.Manual || hadDpiMismatch)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (window.IsVisible)
                    {
                        ApplyExactCenter();
                    }
                }, DispatcherPriority.Loaded);
            }
        };

        window.Opened += onOpened;
    }

    private static (double WidthDip, double HeightDip) ResolveDesiredDipSize(Window window)
    {
        var w = IsValidDimension(window.Width)
            ? window.Width
            : (window.Bounds.Width > 1 ? window.Bounds.Width
                : (window.ClientSize.Width > 1 ? window.ClientSize.Width
                    : (IsValidDimension(window.MinWidth) ? window.MinWidth : DefaultFallbackWidthDip)));

        var h = IsValidDimension(window.Height)
            ? window.Height
            : (window.Bounds.Height > 1 ? window.Bounds.Height
                : (window.ClientSize.Height > 1 ? window.ClientSize.Height
                    : (IsValidDimension(window.MinHeight) ? window.MinHeight : DefaultFallbackHeightDip)));

        return (w, h);
    }

    private static void ApplyFittedSizeIfNeeded(Window window, FittedWindowPlacement placement)
    {
        if (!window.CanResize)
        {
            return;
        }

        if (!window.SizeToContent.HasFlag(SizeToContent.Width) &&
            IsValidDimension(window.Width) &&
            Math.Abs(window.Width - placement.WidthDip) > 0.5)
        {
            window.Width = placement.WidthDip;
        }

        if (!window.SizeToContent.HasFlag(SizeToContent.Height) &&
            IsValidDimension(window.Height) &&
            Math.Abs(window.Height - placement.HeightDip) > 0.5)
        {
            window.Height = placement.HeightDip;
        }
    }

    private static PixelRect GetWindowPhysicalRect(Window window, double fallbackScaling)
    {
        var scale = window.RenderScaling > 0.1
            ? window.RenderScaling
            : (fallbackScaling > 0.1 ? fallbackScaling : 1.0);

        var (wDip, hDip) = ResolveDesiredDipSize(window);
        if (window.ClientSize.Width > 1) wDip = window.ClientSize.Width;
        else if (window.Bounds.Width > 1) wDip = window.Bounds.Width;
        if (window.ClientSize.Height > 1) hDip = window.ClientSize.Height;
        else if (window.Bounds.Height > 1) hDip = window.Bounds.Height;

        return new PixelRect(
            window.Position.X,
            window.Position.Y,
            (int)Math.Round(wDip * scale),
            (int)Math.Round(hDip * scale));
    }

    private static bool IsValidDimension(double value)
        => !double.IsNaN(value) && !double.IsInfinity(value) && value > 0;
}
