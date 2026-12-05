using Avalonia;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.App.Services;

public static class WindowPlacementHelper
{
    public const int ScreenEdgeMarginPx = 12;
    public const int CaretVerticalOffsetPx = 8;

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

    public static PixelPoint ComputeCentered(PixelRect workingArea, int pixelWidth, int pixelHeight)
    {
        var x = workingArea.X + Math.Max(ScreenEdgeMarginPx, (workingArea.Width - pixelWidth) / 2);
        var y = workingArea.Y + Math.Max(ScreenEdgeMarginPx, (workingArea.Height - pixelHeight) / 3);
        return ClampToWorkingArea(x, y, pixelWidth, pixelHeight, workingArea);
    }

    public static PixelPoint ClampToWorkingArea(int x, int y, int pixelWidth, int pixelHeight, PixelRect area)
    {
        var minX = area.X + ScreenEdgeMarginPx;
        var maxX = Math.Max(minX, area.Right - pixelWidth - ScreenEdgeMarginPx);
        var minY = area.Y + ScreenEdgeMarginPx;
        var maxY = Math.Max(minY, area.Bottom - pixelHeight - ScreenEdgeMarginPx);

        return new PixelPoint(
            Math.Clamp(x, minX, maxX),
            Math.Clamp(y, minY, maxY));
    }
}
