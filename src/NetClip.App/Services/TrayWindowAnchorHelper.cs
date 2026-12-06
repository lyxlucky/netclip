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
                if (cursorPosition.HasValue)
                {
                    x = cursorPosition.Value.X - windowWidthPx / 2;
                    // If clicked inside Windows 11 tray overflow flyout well above the taskbar,
                    // still anchor neatly above the taskbar near cursor X so the menu stays grounded.
                    var overflowThresholdPx = (int)Math.Round(240 * safeScale);
                    y = cursorPosition.Value.Y < workingArea.Bottom - overflowThresholdPx
                        ? cursorPosition.Value.Y - windowHeightPx / 2
                        : workingArea.Bottom - windowHeightPx - marginPx;
                }
                else
                {
                    x = workingArea.Right - windowWidthPx - marginPx;
                    y = workingArea.Bottom - windowHeightPx - marginPx;
                }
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
        var minX = workingArea.X + marginPx;
        var maxX = Math.Max(minX, workingArea.Right - windowWidthPx - marginPx);
        var minY = workingArea.Y + marginPx;
        var maxY = Math.Max(minY, workingArea.Bottom - windowHeightPx - marginPx);
        return (Math.Clamp(x, minX, maxX), Math.Clamp(y, minY, maxY));
    }
}
