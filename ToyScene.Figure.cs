using System.Globalization;
using System.Numerics;

namespace DeskShardling;

/// <summary>A drawing as a sheet of glass: panes closed in by its lines. DIPs, the middle of its box at the origin.</summary>
internal sealed class Figure
{
    public required Vector2[][][] Panes;                // per pane: its outline, then its holes
    public required Vector2[][] Lines, Outline;
    public Rgb[]? Colours { get; init; }                // what the thing itself is coloured like; null: any
    public required Vector3[][] Tris;                   // the front cut into facets, z above its edge

    /// <summary>As one text: the parts on a line each, points as "x,y" in lists.</summary>
    public string ToText()
    {
        static string N(float v) => v.ToString("0.0", CultureInfo.InvariantCulture);
        static string Lists(IEnumerable<Vector2[]> l) => string.Join(';', l.Select(p => string.Join(' ', p.Select(v => $"{N(v.X)},{N(v.Y)}"))));
        return string.Join('\n', string.Join('|', Panes.Select(Lists)), Lists(Lines), Lists(Outline),
                           string.Join(';', Tris.Select(t => string.Join(' ', t.Select(v => $"{N(v.X)},{N(v.Y)},{N(v.Z)}")))));
    }

    public static Figure Parse(string text, Rgb[]? colours = null)
    {
        var part = text.Split('\n');
        return new Figure
        {
            Colours = colours,
            Panes = part[0].Split('|').Select(Lists).ToArray(),
            Lines = Lists(part[1]),
            Outline = Lists(part[2]),
            Tris = part[3].Split(';').Select(t => t.Split(' ').Select(p => { var c = Numbers(p); return new Vector3(c[0], c[1], c[2]); }).ToArray()).ToArray(),
        };
        static float[] Numbers(string p) => p.Split(',').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        static Vector2[][] Lists(string s) => s.Split(';').Select(l => l.Split(' ').Select(p => { var c = Numbers(p); return new Vector2(c[0], c[1]); }).ToArray()).ToArray();
    }

    /// <summary>Whether a contour is an outer one rather than a hole.</summary>
    public static bool Outer(Vector2[] c)
    {
        float a = 0;
        for (int i = 0; i < c.Length; i++) { var p = c[i]; var q = c[(i + 1) % c.Length]; a += p.X * q.Y - q.X * p.Y; }
        return a > 0;
    }
}

/// <summary>
/// Now and then the husk left behind is not the cube but a drawing in stained glass (<see cref="FigureStore"/>), its
/// colours dealt out anew each time. It is an ordinary husk otherwise: empty, shows as the toy steps off, breaks at a
/// touch, may be a red one (red all over).
/// </summary>
public sealed partial class ToyScene
{
    private const float FigureDepth = 9;                // DIPs, the glass's thickness
    private const double FigureChance = 0.25;           // per husk an idle act leaves

    /// <summary>Where drawings come from: one per call, null when there is none.</summary>
    internal Func<Figure?>? NextFigure { get; set; }

    /// <summary>The drawing the next husk takes, or null for the pose itself.</summary>
    private Figure? PickFigure()
    {
        if (NextFigure == null) return null;
#if DEBUG
        if (Environment.GetEnvironmentVariable("DS_FIGURE") is { Length: > 0 }) return NextFigure();
#endif
        return _rng.NextDouble() < FigureChance ? NextFigure() : null;
    }

    /// <summary>Leave this drawing here once the toy steps off, in place of any pose waiting to be left; <paramref name="touched"/> is called when the cursor breaks it.</summary>
    internal void LeaveFigure(Figure f, Action? touched = null)
    {
        if (!HuskRoom || State != ToyState.Intact || _morph || _trailLeft > 0) return;
        _pendingHusks.Clear();
        var h = FigureHusk(f, false);
        h.Meant = true;
        h.Touched = touched;
        _pendingHusks.Add(h);
    }

    /// <summary>A husk of a drawing standing where the toy is, turned a little to one side.</summary>
    private Husk FigureHusk(Figure f, bool hot)
    {
        var h = new Husk
        {
            Drawing = f,
            Turn = Pose(Rand(0.2f, 0.45f) * (_rng.Next(2) == 0 ? -1 : 1), RestPitch),
            Size = _size,
            Center = DisplayP,
            LineScale = MathF.Sqrt(_size),
            Hot = hot,
        };
        var tint = hot ? HotTint : Tints[_hueIndex];
        var n = Vector3.Transform(Vector3.UnitZ, h.Turn);
        float diffuse = MathF.Max(0, Vector3.Dot(n, Light)), spec = MathF.Pow(MathF.Max(0, Vector3.Dot(n, HalfVec)), 24);
        var fill = Shade(tint, 0.15f + 0.6f * diffuse + spec);
        h.Fill = fill;
        h.FillA = 0.12f + 0.28f * diffuse;
        bool[][]? edges = null;
        var colours = !hot ? PaneColours(f, out edges) : null;
        h.Tris = f.Tris.Select((t, i) =>
        {
            var w = t.Select(p => new Vector3(h.Center, 0) + Vector3.Transform((p + new Vector3(0, 0, FigureDepth / 2)) * _size, h.Turn)).ToArray();
            var m = Vector3.Normalize(Vector3.Cross(w[1] - w[0], w[2] - w[0]));
            if (m.Z < 0) m = -m;
            float d = MathF.Max(0, Vector3.Dot(m, Light)), s = MathF.Pow(MathF.Max(0, Vector3.Dot(m, HalfVec)), 24);
            if (colours != null)
            {
                var c = colours[i];
                return new Husk.Tri(w, m, edges![i], Shade(c, 0.6f + 0.6f * d + 0.6f * s), 0.5f + 0.3f * d + 0.2f * s, true, c);
            }
            return new Husk.Tri(w, m, [false, false, false], Shade(tint, 0.3f + 0.7f * d + s), 0.22f + 0.4f * d + 0.4f * s, true);
        }).ToArray();
        var all = f.Outline.SelectMany(o => h.Place(o, FigureDepth / 2).Concat(h.Place(o, -FigureDepth / 2))).ToList();
        h.Outline = Hull.Of(all);
        h.Radius = h.Outline.Max(p => Vector2.Distance(p, h.Center));
        float pad = 6 * h.LineScale;
        float minX = all.Min(v => v.X) - pad, minY = all.Min(v => v.Y) - pad;
        h.Bounds = new Rect(minX, minY, all.Max(v => v.X) + pad - minX, all.Max(v => v.Y) + pad - minY);
        return h;
    }

    private static void DrawFigureHusk(Renderer r, Husk h, Figure f)
    {
        const float D = FigureDepth / 2;
        var (fill, fillA) = (h.Fill, h.FillA);
        foreach (var o in f.Outline.Where(Figure.Outer))
            r.Rim(h.Place(o, D).Select(ToVector2).ToList(), h.LineScale, 1);
        foreach (var pane in f.Panes)
        {
            r.FillShape(pane.Select(c => h.Place(c, -D)), fill, 0.07f);
            // The thickness, all sides as one shape so they don't darken where they overlap.
            r.FillShape(pane.SelectMany(c => Sides(h.Place(c, D), h.Place(c, -D))), fill, 0.14f, union: true);
        }
        foreach (var o in f.Outline)
        {
            Vector3[] back = h.Place(o, -D), front = h.Place(o, D);
            r.OutlinePolygon(back, White, 0.3f, 0.8f * h.LineScale);
            for (int i = 0; i < o.Length; i++) r.Line(front[i], back[i], White, 0.3f, 0.6f * h.LineScale);
        }
        // Panes side by side catch the light a little differently.
        foreach (var t in h.Tris)
        {
            r.FillPolygon(t.W, t.Fill, t.FillA);
            r.OutlinePolygon(t.W, White, t.Tint == null ? 0.16f : 0.09f, 0.6f * h.LineScale);     // each side is shared: twice this
        }
        void Seam(Vector3 a, Vector3 b, float width) => r.Line(a, b, White, 0.85f, width * h.LineScale, roundCaps: true);
        foreach (var t in h.Tris)
            for (int i = 0; i < 3; i++)
                if (t.Edge[i]) Seam(t.W[i], t.W[(i + 1) % 3], 0.9f);
        foreach (var l in f.Lines)
        {
            var p = h.Place(l, D);
            for (int i = 1; i < p.Length; i++) Seam(p[i - 1], p[i], 1.2f);
        }
    }

    /// <summary>Four shades of one colour, any: many colours at once break a shape up into patches.</summary>
    private Rgb[] OneColour()
    {
        float hue = Rand(0, 360);
        return [FromHsv(hue, 0.85f, 0.92f), FromHsv(hue + 10, 0.9f, 0.66f), FromHsv(hue - 12, 0.6f, 1), FromHsv(hue + 18, 0.75f, 0.8f)];
    }

    private const float PaneSize = 21;                  // DIPs across, about, of one colour

    /// <summary>
    /// The facets gathered into panes of one colour, no two side by side alike as far as it goes;
    /// <paramref name="edges"/> marks the sides between two panes.
    /// </summary>
    private Rgb[] PaneColours(Figure f, out bool[][] edges)
    {
        var tris = f.Tris;
        var mid = tris.Select(t => ToVector2((t[0] + t[1] + t[2]) / 3)).ToArray();
        // Panes grow round middles as far apart as can be.
        var seeds = new List<Vector2> { mid[_rng.Next(mid.Length)] };
        while (seeds.Count < 14)
        {
            var far = mid.MaxBy(m => seeds.Min(s => Vector2.Distance(s, m)));
            if (seeds.Min(s => Vector2.Distance(s, far)) < PaneSize * 0.8f) break;
            seeds.Add(far);
        }
        var pane = mid.Select(m => Enumerable.Range(0, seeds.Count).MinBy(i => Vector2.Distance(seeds[i], m))).ToArray();

        static (Vector2, Vector2) Side(Vector3 a, Vector3 b)
        {
            Vector2 p = ToVector2(a), q = ToVector2(b);
            return p.X < q.X || p.X == q.X && p.Y < q.Y ? (p, q) : (q, p);
        }
        var sides = new Dictionary<(Vector2, Vector2), int>();
        var beside = new HashSet<(int, int)>();
        edges = tris.Select(_ => new bool[3]).ToArray();
        for (int t = 0; t < tris.Length; t++)
            for (int i = 0; i < 3; i++)
            {
                var side = Side(tris[t][i], tris[t][(i + 1) % 3]);
                if (!sides.TryGetValue(side, out int other)) { sides[side] = t; continue; }
                if (pane[other] == pane[t]) continue;
                edges[t][i] = true;
                beside.Add((pane[t], pane[other]));
                beside.Add((pane[other], pane[t]));
            }
        var order = (f.Colours ?? OneColour()).OrderBy(_ => _rng.Next()).ToArray();
        var of = new int[seeds.Count];
        var used = new int[order.Length];
        for (int p = 0; p < of.Length; p++)
        {
            // Not a neighbour's colour, else the least used one.
            of[p] = Enumerable.Range(0, order.Length).MinBy(c => used[c] + 10 * Enumerable.Range(0, p).Count(q => of[q] == c && beside.Contains((p, q))));
            used[of[p]]++;
        }
        return pane.Select(p => order[of[p]]).ToArray();
    }

    private static IEnumerable<Vector3[]> Sides(Vector3[] a, Vector3[] b)
    {
        for (int i = 0; i < a.Length; i++)
        {
            int j = (i + 1) % a.Length;
            var q = new[] { a[i], a[j], b[j], b[i] };
            float area = 0;
            for (int k = 0; k < 4; k++) { var u = q[k]; var v = q[(k + 1) % 4]; area += u.X * v.Y - v.X * u.Y; }
            if (area < 0) Array.Reverse(q);             // all the same way round, or overlaps would cancel out
            yield return q;
        }
    }

    /// <summary>For the weather test: a chance pose is due now.</summary>
    internal void TestHuskDue() => _huskDue = true;

    /// <summary>For the figure tests: have a husk of a drawing waiting where the toy stands, or shown at once.</summary>
    internal void TestFigureHusk(Figure f, bool hot, bool show = false)
    {
        var h = FigureHusk(f, hot);
        _pendingHusks.Clear();
        if (!show) { _pendingHusks.Add(h); return; }
        _husks.Clear();
        h.Opacity = 1;
        _husks.Add(h);
    }

#if DEBUG
    private double _figureDemoAt = 3;

    /// <summary>Debug aid: with DS_FIGURE set, whenever no husks are left and the toy rests, six of the stock are laid beside it.</summary>
    private void FigureDemo()
    {
        if (Field == null || NextFigure == null || Environment.GetEnvironmentVariable("DS_FIGURE") is not { Length: > 0 }) return;
        if (_husks.Count > 0 || !Calm) { _figureDemoAt = _time + 3; return; }
        if (_time < _figureDemoAt) return;
        _figureDemoAt = _time + 3;
        var a = Field.Areas[Field.AreaFor(P)];
        float step = 120 * MathF.Max(1, _size), away = P.Y > a.Top + a.Height / 2 ? -step : step;
        float left = Math.Clamp(P.X - step, (float)a.Left + step / 2, (float)a.Right - 2.5f * step);
        for (int i = 0; i < 6 && NextFigure() is { } f; i++)
        {
            var h = FigureHusk(f, false);
            h.Move(new Vector2(left + i % 3 * step, P.Y + away * (1 + i / 3)) - h.Center);
            h.Id = _nextHuskId++;
            _husks.Add(h);
        }
    }
#endif
}
