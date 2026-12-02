using System.Numerics;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace DeskShardling;

/// <summary>
/// The few drawing operations the scene needs, on top of a Direct2D render target
/// (a composition swap chain on screen, or a WIC bitmap for the icon). Coordinates are scene DIPs;
/// the caller sets the target's transform and DPI. Colours are straight (not premultiplied) alpha.
/// </summary>
public sealed class Renderer : IDisposable
{
    private readonly ID2D1Factory _factory;
    private readonly ID2D1RenderTarget _rt;
    private readonly ID2D1SolidColorBrush _brush;
    private readonly ID2D1StrokeStyle _roundCaps;
    private readonly Dictionary<Rgb, ID2D1RadialGradientBrush> _glows = new();

    /// <summary>Multiplies every alpha drawn (dimming while asleep).</summary>
    public float Opacity { get; set; } = 1;

    public Renderer(ID2D1Factory factory, ID2D1RenderTarget rt)
    {
        _factory = factory;
        _rt = rt;
        _brush = rt.CreateSolidColorBrush(new Color4(1, 1, 1, 1));
        _roundCaps = factory.CreateStrokeStyle(new StrokeStyleProperties
        {
            StartCap = CapStyle.Round,
            EndCap = CapStyle.Round,
        });
    }

    private ID2D1SolidColorBrush Brush(Rgb c, float alpha)
    {
        _brush.Color = new Color4(c.R / 255f, c.G / 255f, c.B / 255f, Math.Clamp(alpha * Opacity, 0, 1));
        return _brush;
    }

    /// <summary>Fill a convex polygon (x, y of each point; z ignored).</summary>
    public void FillPolygon(IReadOnlyList<Vector3> pts, Rgb c, float alpha)
    {
        using var geo = _factory.CreatePathGeometry();
        using (var sink = geo.Open())
        {
            sink.BeginFigure(new Vector2(pts[0].X, pts[0].Y), FigureBegin.Filled);
            for (int i = 1; i < pts.Count; i++) sink.AddLine(new Vector2(pts[i].X, pts[i].Y));
            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }
        _rt.FillGeometry(geo, Brush(c, alpha));
    }

    /// <summary>Outline a polygon edge by edge: separate segments have no joins, so no miter spikes.</summary>
    public void OutlinePolygon(IReadOnlyList<Vector3> pts, Rgb c, float alpha, float width)
    {
        for (int i = 0; i < pts.Count; i++)
            Line(pts[i], pts[(i + 1) % pts.Count], c, alpha, width);
    }

    public void Line(Vector3 a, Vector3 b, Rgb c, float alpha, float width, bool roundCaps = false)
    {
        if (roundCaps) _rt.DrawLine(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y), Brush(c, alpha), width, _roundCaps);
        else _rt.DrawLine(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y), Brush(c, alpha), width);
    }

    public void FillRoundedRect(Vector2 topLeft, Vector2 size, float radius, Rgb c) =>
        _rt.FillRoundedRectangle(new RoundedRectangle(
            new System.Drawing.RectangleF(topLeft.X, topLeft.Y, size.X, size.Y), radius, radius), Brush(c, 1));

    /// <summary>A soft disc fading from <paramref name="alpha"/> at the center to nothing at the rim.</summary>
    public void Glow(Vector2 center, float radius, Rgb c, float alpha)
    {
        if (!_glows.TryGetValue(c, out var brush))
        {
            var col = new Color4(c.R / 255f, c.G / 255f, c.B / 255f, 1);
            using var stops = _rt.CreateGradientStopCollection(new[]
            {
                new GradientStop(0, col),
                new GradientStop(0.5f, new Color4(col.R, col.G, col.B, 0.55f)),
                new GradientStop(1, new Color4(col.R, col.G, col.B, 0)),
            });
            brush = _rt.CreateRadialGradientBrush(new RadialGradientBrushProperties(Vector2.Zero, Vector2.Zero, 1, 1), stops);
            _glows[c] = brush;
        }
        brush.Center = center;
        brush.RadiusX = brush.RadiusY = radius;
        brush.Opacity = Math.Clamp(alpha * Opacity, 0, 1);
        _rt.FillEllipse(new Ellipse(center, radius, radius), brush);
    }

    public void Dispose()
    {
        foreach (var g in _glows.Values) g.Dispose();
        _roundCaps.Dispose();
        _brush.Dispose();
    }
}
