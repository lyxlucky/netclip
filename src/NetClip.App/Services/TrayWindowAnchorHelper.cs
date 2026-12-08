using NetClip.Core.Abstractions;

namespace NetClip.App.Services;

public enum TaskbarEdge
{
    Bottom = 0,
    Top = 1,
    Left = 2,
    Right = 3
}

public enum TraySubmenuSide
{
    Left = 0,
    Right = 1
}

public readonly record struct PixelRectBox(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

public readonly record struct TrayAnchorPlacement(int X, int Y, TaskbarEdge Edge);

/// <summary>
/// Pure geometry calculator for TrayPopoverWindow positioning:
/// - Deactivate-vs-Click debounce guard
/// - Taskbar edge detection (Bottom / Top / Left / Right) across multi-monitor DPI scaling
/// - Cursor / tray-overflow anchoring clamped strictly within screen WorkingArea
/// - Cascading submenu side auto-flip (Left / Right) and live height-change re-anchoring
/// </summary>
public static class TrayWindowAnchorHelper
{
    public const int DefaultDeactivateDebounceMs = 220;
    public const int TrayClickDeactivateDebounceMs = 350;
    public const double DefaultEstimatedPopoverHeightDip = 430;

    public static bool ShouldSuppressToggleAfterDeactivate(
        long lastDeactivatedTickMs,
        long nowTickMs,
        int debounceMs = DefaultDeactivateDebounceMs)
    {
        if (lastDeactivatedTickMs <= 0 || debounceMs <= 0)
        {
            return false;
        }

        var elapsed = nowTickMs - lastDeactivatedTickMs;
        return elapsed >= 0 && elapsed < debounceMs;
    }

    public static PixelRectBox AdjustWorkingAreaForAutoHideTaskbar(
        PixelRectBox screenBounds,
        PixelRectBox workingArea,
        PixelRectBox? taskbarBounds)
    {
        var bottomInset = Math.Max(0, screenBounds.Bottom - workingArea.Bottom);
        var topInset = Math.Max(0, workingArea.Y - screenBounds.Y);
        var leftInset = Math.Max(0, workingArea.X - screenBounds.X);
        var rightInset = Math.Max(0, screenBounds.Right - workingArea.Right);
        if (bottomInset > 0 || topInset > 0 || leftInset > 0 || rightInset > 0)
        {
            return workingArea;
        }

        if (taskbarBounds is not { Width: > 0, Height: > 0 } tb ||
            screenBounds.Width <= 0 || screenBounds.Height <= 0)
        {
            return workingArea;
        }

        if (tb.Width >= tb.Height)
        {
            var overlapX = Math.Min(screenBounds.Right, tb.Right) - Math.Max(screenBounds.X, tb.X);
            if (overlapX <= screenBounds.Width / 2 || tb.Bottom < screenBounds.Y || tb.Y > screenBounds.Bottom)
            {
                return workingArea;
            }

            var inset = Math.Clamp(tb.Height, 0, screenBounds.Height / 3);
            if (inset <= 0)
            {
                return workingArea;
            }

            var isTopEdge = tb.Y + tb.Height / 2 < screenBounds.Y + screenBounds.Height / 2;
            return isTopEdge
                ? new PixelRectBox(workingArea.X, workingArea.Y + inset, workingArea.Width, Math.Max(1, workingArea.Height - inset))
                : new PixelRectBox(workingArea.X, workingArea.Y, workingArea.Width, Math.Max(1, workingArea.Height - inset));
        }

        var overlapY = Math.Min(screenBounds.Bottom, tb.Bottom) - Math.Max(screenBounds.Y, tb.Y);
        if (overlapY <= screenBounds.Height / 2 || tb.Right < screenBounds.X || tb.X > screenBounds.Right)
        {
            return workingArea;
        }

        var sideInset = Math.Clamp(tb.Width, 0, screenBounds.Width / 3);
        if (sideInset <= 0)
        {
            return workingArea;
        }

        var isLeftEdge = tb.X + tb.Width / 2 < screenBounds.X + screenBounds.Width / 2;
        return isLeftEdge
            ? new PixelRectBox(workingArea.X + sideInset, workingArea.Y, Math.Max(1, workingArea.Width - sideInset), workingArea.Height)
            : new PixelRectBox(workingArea.X, workingArea.Y, Math.Max(1, workingArea.Width - sideInset), workingArea.Height);
    }

    public static TaskbarEdge DetectTaskbarEdge(PixelRectBox screenBounds, PixelRectBox workingArea)
    {
        var bottomInset = Math.Max(0, screenBounds.Bottom - workingArea.Bottom);
        var topInset = Math.Max(0, workingArea.Y - screenBounds.Y);
        var leftInset = Math.Max(0, workingArea.X - screenBounds.X);
        var rightInset = Math.Max(0, screenBounds.Right - workingArea.Right);

        var maxInset = Math.Max(Math.Max(bottomInset, topInset), Math.Max(leftInset, rightInset));
        if (maxInset == 0)
        {
            return TaskbarEdge.Bottom;
        }

        if (bottomInset == maxInset) return TaskbarEdge.Bottom;
        if (topInset == maxInset) return TaskbarEdge.Top;
        if (leftInset == maxInset) return TaskbarEdge.Left;
        return TaskbarEdge.Right;
    }

    public static TrayAnchorPlacement ComputeAnchoredPosition(
        PixelRectBox screenBounds,
        PixelRectBox workingArea,
        double scaling,
        ScreenPoint? cursorPosition,
        int windowWidthPx,
        int windowHeightPx,
        int marginDip = 8)
    {
        var safeScale = scaling > 0.1 ? scaling : 1.0;
        var marginPx = (int)Math.Round(marginDip * safeScale);
        var edge = DetectTaskbarEdge(screenBounds, workingArea);

        int x;
        int y;

        switch (edge)
        {
            case TaskbarEdge.Top:
                x = cursorPosition.HasValue
                    ? cursorPosition.Value.X - windowWidthPx / 2
                    : workingArea.Right - windowWidthPx - marginPx;
                y = workingArea.Y + marginPx;
                break;

            case TaskbarEdge.Left:
                x = workingArea.X + marginPx;
                y = cursorPosition.HasValue
                    ? cursorPosition.Value.Y - windowHeightPx / 2
                    : workingArea.Bottom - windowHeightPx - marginPx;
                break;

            case TaskbarEdge.Right:
                x = workingArea.Right - windowWidthPx - marginPx;
                y = cursorPosition.HasValue
                    ? cursorPosition.Value.Y - windowHeightPx / 2
                    : workingArea.Bottom - windowHeightPx - marginPx;
                break;

            default: // TaskbarEdge.Bottom
                x = cursorPosition.HasValue
                    ? cursorPosition.Value.X - windowWidthPx / 2
                    : workingArea.Right - windowWidthPx - marginPx;
                // Always anchor neatly above the taskbar near cursor X (including Windows 11 tray
                // overflow flyout clicks and right-click menu launches) so the menu stays grounded.
                y = workingArea.Bottom - windowHeightPx - marginPx;
                break;
        }

        (x, y) = ClampToWorkingArea(x, y, windowWidthPx, windowHeightPx, workingArea, marginPx);
        return new TrayAnchorPlacement(x, y, edge);
    }

    public static TraySubmenuSide ResolvePreferredSubmenuSide(
        int primaryWindowX,
        int collapsedWidthPx,
        int submenuExpansionWidthPx,
        PixelRectBox workingArea,
        double scaling,
        int marginDip = 8)
    {
        var safeScale = scaling > 0.1 ? scaling : 1.0;
        var marginPx = (int)Math.Round(marginDip * safeScale);

        var fitsLeft = primaryWindowX - submenuExpansionWidthPx >= workingArea.X + marginPx;
        var fitsRight = primaryWindowX + collapsedWidthPx + submenuExpansionWidthPx <= workingArea.Right - marginPx;

        if (fitsLeft)
        {
            return TraySubmenuSide.Left;
        }

        if (fitsRight)
        {
            return TraySubmenuSide.Right;
        }

        // Neither side fits cleanly; pick the side with more remaining horizontal space
        var leftSpace = primaryWindowX - workingArea.X;
        var rightSpace = workingArea.Right - (primaryWindowX + collapsedWidthPx);
        return rightSpace > leftSpace ? TraySubmenuSide.Right : TraySubmenuSide.Left;
    }

    public static (int X, int Y) ComputeSubmenuTogglePosition(
        int currentX,
        int currentY,
        int collapsedWidthPx,
        int expandedWidthPx,
        int windowHeightPx,
        bool expanding,
        TraySubmenuSide side,
        PixelRectBox workingArea,
        double scaling,
        int marginDip = 8)
    {
        var safeScale = scaling > 0.1 ? scaling : 1.0;
        var marginPx = (int)Math.Round(marginDip * safeScale);
        var deltaPx = Math.Max(0, expandedWidthPx - collapsedWidthPx);
        var targetWidthPx = expanding ? expandedWidthPx : collapsedWidthPx;

        var nextX = side == TraySubmenuSide.Left
            ? (expanding ? currentX - deltaPx : currentX + deltaPx)
            : currentX;

        return ClampToWorkingArea(nextX, currentY, targetWidthPx, windowHeightPx, workingArea, marginPx);
    }

    public static (int X, int Y) ReanchorForHeightChange(
        int currentX,
        int currentY,
        int windowWidthPx,
        int previousHeightPx,
        int newHeightPx,
        TaskbarEdge edge,
        PixelRectBox workingArea,
        double scaling,
        int marginDip = 8)
    {
        var safeScale = scaling > 0.1 ? scaling : 1.0;
        var marginPx = (int)Math.Round(marginDip * safeScale);
        var nextY = edge == TaskbarEdge.Bottom
            ? currentY + (previousHeightPx - newHeightPx)
            : currentY;

        return ClampToWorkingArea(currentX, nextY, windowWidthPx, newHeightPx, workingArea, marginPx);
    }

    public static (int X, int Y) ClampToWorkingArea(
        int x,
        int y,
        int windowWidthPx,
        int windowHeightPx,
        PixelRectBox workingArea,
        int marginPx)
    {
        var safeW = Math.Max(0, windowWidthPx);
        var safeH = Math.Max(0, windowHeightPx);
        var safeMargin = Math.Max(0, marginPx);
        var effectiveMarginX = safeW + safeMargin * 2 <= workingArea.Width ? safeMargin : 0;
        var effectiveMarginY = safeH + safeMargin * 2 <= workingArea.Height ? safeMargin : 0;

        var minX = workingArea.X + effectiveMarginX;
        var maxX = Math.Max(minX, workingArea.Right - safeW - effectiveMarginX);
        var minY = workingArea.Y + effectiveMarginY;
        var maxY = Math.Max(minY, workingArea.Bottom - safeH - effectiveMarginY);
        return (Math.Clamp(x, minX, maxX), Math.Clamp(y, minY, maxY));
    }
}
