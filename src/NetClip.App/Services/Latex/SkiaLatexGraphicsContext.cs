using CSharpMath.Rendering.FrontEnd;
using SkiaSharp;
using DrawingColor = System.Drawing.Color;

namespace NetClip.App.Services.Latex;

/// <summary>
/// Thin SkiaSharp 3.119.x graphics backend for CSharpMath.Rendering (netstandard2.0),
/// avoiding third-party UI/SkiaSharp version mismatches while rendering directly to SKCanvas.
/// </summary>
internal sealed class SkiaLatexGraphicsContext : ICanvas
{
    private readonly SKCanvas _canvas;

    public SkiaLatexGraphicsContext(SKCanvas canvas, float width, float height)
    {
        _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
        Width = width;
        Height = height;
    }

    public float Width { get; }
    public float Height { get; }
    public DrawingColor DefaultColor { get; set; } = DrawingColor.Black;
    public DrawingColor? CurrentColor { get; set; }
    public PaintStyle CurrentStyle { get; set; } = PaintStyle.Fill;

    public CSharpMath.Rendering.FrontEnd.Path StartNewPath() => new SkiaLatexPath(this);

    public void DrawLine(float x1, float y1, float x2, float y2, float lineThickness)
    {
        if (CurrentStyle == PaintStyle.Stroke)
        {
            this.StrokeLineOutline(x1, y1, x2, y2, lineThickness);
            return;
        }

        using var paint = CreatePaint(SKPaintStyle.Stroke, ResolveColor(null));
        paint.StrokeWidth = Math.Max(0.5f, lineThickness);
        paint.StrokeCap = SKStrokeCap.Butt;
        _canvas.DrawLine(x1, y1, x2, y2, paint);
    }

    public void StrokeRect(float left, float top, float width, float height)
    {
        using var paint = CreatePaint(SKPaintStyle.Stroke, ResolveColor(null));
        paint.StrokeWidth = 1f;
        _canvas.DrawRect(SKRect.Create(left, top, width, height), paint);
    }

    public void FillRect(float left, float top, float width, float height)
    {
        using var paint = CreatePaint(SKPaintStyle.Fill, ResolveColor(null));
        _canvas.DrawRect(SKRect.Create(left, top, width, height), paint);
    }

    public void Save() => _canvas.Save();
    public void Translate(float dx, float dy) => _canvas.Translate(dx, dy);
    public void Scale(float sx, float sy) => _canvas.Scale(sx, sy);
    public void Restore() => _canvas.Restore();

    internal void DrawPath(SKPath skPath, DrawingColor? overrideForeground)
    {
        var paintStyle = CurrentStyle == PaintStyle.Stroke ? SKPaintStyle.Stroke : SKPaintStyle.Fill;
        using var paint = CreatePaint(paintStyle, ResolveColor(overrideForeground));
        if (paintStyle == SKPaintStyle.Stroke)
        {
            paint.StrokeWidth = 1f;
        }

        _canvas.DrawPath(skPath, paint);
    }

    private SKColor ResolveColor(DrawingColor? overrideColor)
    {
        var c = overrideColor ?? CurrentColor ?? DefaultColor;
        return new SKColor(c.R, c.G, c.B, c.A);
    }

    private static SKPaint CreatePaint(SKPaintStyle style, SKColor color) => new()
    {
        IsAntialias = true,
        Style = style,
        Color = color
    };

    private sealed class SkiaLatexPath : CSharpMath.Rendering.FrontEnd.Path
    {
        private readonly SkiaLatexGraphicsContext _owner;
        private readonly SKPath _skPath = new();
        private bool _disposed;

        public SkiaLatexPath(SkiaLatexGraphicsContext owner)
        {
            _owner = owner;
        }

        public override DrawingColor? Foreground { get; set; }

        public override void MoveTo(float x0, float y0) => _skPath.MoveTo(x0, y0);
        public override void LineTo(float x1, float y1) => _skPath.LineTo(x1, y1);
        public override void Curve3(float x1, float y1, float x2, float y2) => _skPath.QuadTo(x1, y1, x2, y2);
        public override void Curve4(float x1, float y1, float x2, float y2, float x3, float y3) => _skPath.CubicTo(x1, y1, x2, y2, x3, y3);
        public override void CloseContour() => _skPath.Close();

        public override void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _owner.DrawPath(_skPath, Foreground);
            }
            finally
            {
                _skPath.Dispose();
            }
        }
    }
}

internal sealed class SkiaMathPainter : MathPainter<SKCanvas, SKColor>
{
    public float LogicalCanvasWidth { get; set; }
    public float LogicalCanvasHeight { get; set; }

    public override DrawingColor WrapColor(SKColor color)
        => DrawingColor.FromArgb(color.Alpha, color.Red, color.Green, color.Blue);

    public override SKColor UnwrapColor(DrawingColor color)
        => new(color.R, color.G, color.B, color.A);

    public override ICanvas WrapCanvas(SKCanvas canvas)
        => new SkiaLatexGraphicsContext(canvas, LogicalCanvasWidth, LogicalCanvasHeight);
}
