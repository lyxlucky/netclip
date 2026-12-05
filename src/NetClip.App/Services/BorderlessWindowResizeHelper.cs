using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace NetClip.App.Services;

/// <summary>
/// Enables edge & corner resize dragging on borderless Avalonia windows (WindowDecorations="None")
/// using static cached Cursor instances (zero per-mouse-move allocations).
/// </summary>
public static class BorderlessWindowResizeHelper
{
    private static readonly Cursor CursorNS = new(StandardCursorType.SizeNorthSouth);
    private static readonly Cursor CursorWE = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor CursorNWSE = new(StandardCursorType.TopLeftCorner);
    private static readonly Cursor CursorNESW = new(StandardCursorType.TopRightCorner);

    public static void Attach(Window window, double gripSize = 6.0)
    {
        window.AddHandler(InputElement.PointerMovedEvent, (sender, e) =>
        {
            if (window.WindowState == WindowState.Maximized || !window.CanResize)
            {
                window.Cursor = Cursor.Default;
                return;
            }

            var edge = HitTestEdge(window.Bounds, e.GetPosition(window), gripSize);
            window.Cursor = edge switch
            {
                WindowEdge.North or WindowEdge.South => CursorNS,
                WindowEdge.East or WindowEdge.West => CursorWE,
                WindowEdge.NorthWest or WindowEdge.SouthEast => CursorNWSE,
                WindowEdge.NorthEast or WindowEdge.SouthWest => CursorNESW,
                _ => Cursor.Default
            };
        }, RoutingStrategies.Tunnel);

        window.AddHandler(InputElement.PointerPressedEvent, (sender, e) =>
        {
            if (window.WindowState == WindowState.Maximized || !window.CanResize)
            {
                return;
            }

            if (!e.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
            {
                return;
            }

            var edge = HitTestEdge(window.Bounds, e.GetPosition(window), gripSize);
            if (edge.HasValue)
            {
                window.BeginResizeDrag(edge.Value, e);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    public static WindowEdge? HitTestEdge(Rect bounds, Point p, double gripSize = 6.0)
    {
        var w = bounds.Width;
        var h = bounds.Height;
        if (w <= gripSize * 2 || h <= gripSize * 2)
        {
            return null;
        }

        var left = p.X <= gripSize;
        var right = p.X >= w - gripSize;
        var top = p.Y <= gripSize;
        var bottom = p.Y >= h - gripSize;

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
