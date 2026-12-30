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
    private readonly ID2D1StrokeStyle _roundCaps, _roundJoins;
    private readonly Dictionary<Rgb, ID2D1RadialGradientBrush> _glows = new();

    private ID2D1StrokeStyle? _dotted;                  // built on first use

    /// <summary>Draw plain (square-ended) <see cref="Line"/>s dotted: one line width on, one off.</summary>
    public bool Dotted { get; set; }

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
        _roundJoins = factory.CreateStrokeStyle(new StrokeStyleProperties { LineJoin = LineJoin.Round });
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

    /// <summary>Fill outlines of any shape as one: holes stay open, or with <paramref name="union"/> overlaps count once.</summary>
    public void FillShape(IEnumerable<Vector3[]> outlines, Rgb c, float alpha, bool union = false)
    {
        using var geo = _factory.CreatePathGeometry();
        using (var sink = geo.Open())
        {
            sink.SetFillMode(union ? FillMode.Winding : FillMode.Alternate);
            foreach (var o in outlines)
            {
                sink.BeginFigure(new Vector2(o[0].X, o[0].Y), FigureBegin.Filled);
                for (int i = 1; i < o.Length; i++) sink.AddLine(new Vector2(o[i].X, o[i].Y));
                sink.EndFigure(FigureEnd.Closed);
            }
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
        else if (Dotted)
        {
            _dotted ??= _factory.CreateStrokeStyle(new StrokeStyleProperties { DashStyle = DashStyle.Custom }, new[] { 1f, 1f });
            _rt.DrawLine(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y), Brush(c, alpha), width, _dotted);
        }
        else _rt.DrawLine(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y), Brush(c, alpha), width);
    }

    private static readonly Rgb ShadowColor = new(0, 0, 0);

    // Rim strokes around the outline: widest and faintest first, so the shadow fades outward.
    private static readonly (float Width, float Alpha)[] RimStrokes = { (7f, 0.14f), (4.5f, 0.18f), (2.4f, 0.24f) };

    /// <summary>Extra width factor for <see cref="Rim"/>; the icon export narrows it to fit the cube larger.</summary>
    public float RimScale { get; set; } = 1;

    /// <summary>
    /// A soft dark rim along a closed outline, so the white lines still read on a light background
    /// (on a dark one it doesn't show). <paramref name="scale"/> widens the strokes.
    /// </summary>
    public void Rim(IReadOnlyList<Vector2> outline, float scale, float alpha)
    {
        if (outline.Count < 3) return;
        scale *= RimScale;
        using var geo = _factory.CreatePathGeometry();
        using (var sink = geo.Open())
        {
            sink.BeginFigure(outline[0], FigureBegin.Hollow);
            for (int i = 1; i < outline.Count; i++) sink.AddLine(outline[i]);
            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }
        foreach (var (w, a) in RimStrokes)
            _rt.DrawGeometry(geo, Brush(ShadowColor, a * alpha), w * scale, _roundJoins);
    }

    /// <summary>A dark round-capped underlay for a line, <paramref name="pad"/> wider on each side.</summary>
    public void LineShadow(Vector3 a, Vector3 b, float alpha, float width, float pad) =>
        _rt.DrawLine(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y), Brush(ShadowColor, alpha), width + 2 * pad, _roundCaps);

    public void Text(Vortice.DirectWrite.IDWriteTextLayout layout, Vector2 origin, Rgb c, float alpha) =>
        _rt.DrawTextLayout(origin, layout, Brush(c, alpha));

    /// <summary>A plain square box with a thin edge: something shown, not said.</summary>
    public void Card(Rect box, Rgb fill, float fillA, Rgb edge, float edgeA)
    {
        var r = new Vortice.Mathematics.Rect((float)box.X, (float)box.Y, (float)box.Width, (float)box.Height);
        _rt.FillRectangle(r, Brush(fill, fillA));
        _rt.DrawRectangle(r, Brush(edge, edgeA), 1);
    }

    /// <summary>
    /// A standing sheet of dark glass: its front, lit from the upper left with a slanting sheen across it, and
    /// its thickness (<paramref name="depth"/>) showing along the right and the bottom. Within <paramref name="box"/>.
    /// </summary>
    public void Sheet(Rect box, float depth)
    {
        float x0 = (float)box.Left, y0 = (float)box.Top, x2 = (float)box.Right, y2 = (float)box.Bottom;
        float x1 = x2 - depth, y1 = y2 - depth, w = x1 - x0, h = y1 - y0;
        Vector3 V(float x, float y) => new(x, y, 0);
        var white = new Rgb(255, 255, 255);
        var side = new[] { V(x1, y0), V(x2, y0 + depth), V(x2, y2), V(x1, y1) };
        var under = new[] { V(x0, y1), V(x1, y1), V(x2, y2), V(x0 + depth, y2) };
        FillPolygon(side, new Rgb(74, 90, 102), 0.85f);
        FillPolygon(under, new Rgb(44, 54, 64), 0.85f);
        OutlinePolygon(side, white, 0.16f, 1);
        OutlinePolygon(under, white, 0.12f, 1);

        Card(new Rect(x0, y0, w, h), new Rgb(12, 14, 18), 0.88f, white, 0.24f);
        float slant = MathF.Min(0.55f * h, 0.5f * w);
        using (var stops = _rt.CreateGradientStopCollection(new[]
               {
                   new GradientStop(0, new Color4(1, 1, 1, 0.13f * Opacity)),
                   new GradientStop(1, new Color4(1, 1, 1, 0.015f * Opacity)),
               }))
        using (var sheen = _rt.CreateLinearGradientBrush(new LinearGradientBrushProperties(new Vector2(x0, y0), new Vector2(x0, y1)), stops))
            foreach (var (from, to) in new[] { (0.56f, 0.80f), (0.84f, 0.88f) })
            {
                using var geo = _factory.CreatePathGeometry();
                using (var sink = geo.Open())
                {
                    sink.BeginFigure(new Vector2(x0 + from * w, y0), FigureBegin.Filled);
                    sink.AddLine(new Vector2(x0 + to * w, y0));
                    sink.AddLine(new Vector2(x0 + to * w - slant, y1));
                    sink.AddLine(new Vector2(x0 + from * w - slant, y1));
                    sink.EndFigure(FigureEnd.Closed);
                    sink.Close();
                }
                _rt.FillGeometry(geo, sheen);
            }
        Line(V(x0, y0), V(x1, y0), white, 0.40f, 1);    // the edges facing the light
        Line(V(x0, y0), V(x0, y1), white, 0.25f, 1);
    }

    /// <summary>
    /// A speech bubble: a rounded box (<paramref name="box"/>, DIPs) with a tail at x = <paramref name="tailX"/>
    /// pointing down (or up) by <paramref name="tailH"/>. Filled in two layers (base, then a tint) and outlined
    /// with round joins, so the sharp tail tip doesn't spike.
    /// </summary>
    public void SpeechBubble(Rect box, float radius, float tailX, float tailH, bool tailDown,
                             Rgb fill, float fillA, Rgb tint, float tintA, Rgb edge, float edgeA)
    {
        float x0 = (float)box.Left, y0 = (float)box.Top, x1 = (float)box.Right, y1 = (float)box.Bottom;
        const float tw = 7;                                          // half the tail's base
        tailX = Math.Clamp(tailX, x0 + radius + tw, x1 - radius - tw);

        using var geo = _factory.CreatePathGeometry();
        using (var sink = geo.Open())
        {
            void Corner(float cx, float cy, float from)                // quarter circle, as short segments
            {
                for (int i = 1; i <= 6; i++)
                {
                    float a = from + MathF.PI / 2 * i / 6;
                    sink.AddLine(new Vector2(cx + radius * MathF.Cos(a), cy + radius * MathF.Sin(a)));
                }
            }
            sink.BeginFigure(new Vector2(x0 + radius, y0), FigureBegin.Filled);
            if (!tailDown)
            {
                sink.AddLine(new Vector2(tailX - tw, y0));
                sink.AddLine(new Vector2(tailX, y0 - tailH));
                sink.AddLine(new Vector2(tailX + tw, y0));
            }
            sink.AddLine(new Vector2(x1 - radius, y0));
            Corner(x1 - radius, y0 + radius, -MathF.PI / 2);
            sink.AddLine(new Vector2(x1, y1 - radius));
            Corner(x1 - radius, y1 - radius, 0);
            if (tailDown)
            {
                sink.AddLine(new Vector2(tailX + tw, y1));
                sink.AddLine(new Vector2(tailX, y1 + tailH));
                sink.AddLine(new Vector2(tailX - tw, y1));
            }
            sink.AddLine(new Vector2(x0 + radius, y1));
            Corner(x0 + radius, y1 - radius, MathF.PI / 2);
            sink.AddLine(new Vector2(x0, y0 + radius));
            Corner(x0 + radius, y0 + radius, MathF.PI);
            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }
        _rt.FillGeometry(geo, Brush(fill, fillA));
        _rt.FillGeometry(geo, Brush(tint, tintA));
        _rt.DrawGeometry(geo, Brush(edge, edgeA), 1, _roundJoins);
        // A faint sheen along the top, like the cube's glass.
        _rt.DrawLine(new Vector2(x0 + radius, y0 + 1.5f), new Vector2(x1 - radius, y0 + 1.5f), Brush(edge, edgeA * 0.35f), 1);
    }

    /// <summary>A brush for text drawing effects (per-range colour in a text layout).</summary>
    public ID2D1SolidColorBrush NewBrush(Rgb c, float alpha) =>
        _rt.CreateSolidColorBrush(new Color4(c.R / 255f, c.G / 255f, c.B / 255f, alpha));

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
        _roundJoins.Dispose();
        _dotted?.Dispose();
        _brush.Dispose();
    }
}
