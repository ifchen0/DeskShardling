using System.Numerics;
using Vortice.WIC;

namespace DeskShardling;

/// <summary>
/// Turns a picture of a drawing into a <see cref="Figure"/>: its lines straightened into long sides, the areas they
/// close in as panes, each cut into raised facets. A drawing that wouldn't read as glass (open, crowded, mostly
/// loose strokes) gives null and the reason.
/// </summary>
internal static class FigureMaker
{
    private const int M = 256, N = 128;                 // the picture is worked on at M across, its lines thinned at N
    private const float Span = 72;                      // DIPs, the longer side of a figure
    private const float Straight = 1.5f;                // DIPs the sides may leave the drawn line by
    private const float Facet = 13;                     // DIPs
    private const int MaxPanes = 9, MaxSides = 130, MaxFacets = 170;

    /// <summary>How dark each pixel is, 0 to 1, on white; row by row.</summary>
    public sealed record Picture(int W, int H, float[] Ink);

    public static Picture Decode(byte[] file)
    {
        using var wic = new IWICImagingFactory();
        using var stream = new MemoryStream(file);
        using var decoder = wic.CreateDecoderFromStream(stream);
        using var frame = decoder.GetFrame(0);
        using var bgra = wic.CreateFormatConverter();
        bgra.Initialize(frame, PixelFormat.Format32bppBGRA, BitmapDitherType.None, null, 0, BitmapPaletteType.Custom);
        int w = bgra.Size.Width, h = bgra.Size.Height;
        var px = new byte[w * h * 4];
        bgra.CopyPixels((uint)(w * 4), px);
        var ink = new float[w * h];
        for (int i = 0; i < ink.Length; i++)
            ink[i] = (1 - (0.114f * px[i * 4] + 0.587f * px[i * 4 + 1] + 0.299f * px[i * 4 + 2]) / 255) * px[i * 4 + 3] / 255;
        // White on nothing: the shape is where there is anything at all.
        if (ink.All(v => v < 0.235f)) for (int i = 0; i < ink.Length; i++) ink[i] = px[i * 4 + 3] / 255f;
        return new Picture(w, h, ink);
    }

    public static Figure? Make(Picture pic, out string why)
    {
        why = "";
        if (Fit(pic, M) is not { } fine || Fit(pic, N) is not { } coarse) { why = "empty"; return null; }
        var rng = new Random(pic.W * 31 + pic.H);
        float unit = (M - 16) / Span;                   // pixels per DIP

        // Solid areas: a silhouette, whose own outline is taken. Otherwise its lines.
        var core = coarse.Select(v => v > 0.5f).ToArray();
        for (int i = 0; i < 4; i++) core = Grow(core, N, false);
        bool solid = core.Count(v => v) > N * N * 0.05;

        var panes = new List<List<Vector2[]>>();
        var lines = new List<Vector2[]>();
        List<Vector2[]> outline;
        if (solid)
        {
            foreach (var part in Parts(fine.Select(v => v > 0.5f).ToArray(), M, (int)(M * M * 0.004)))
                panes.Add(Contours(part, Straight * unit, true));
            panes.RemoveAll(p => p.Count == 0);
            lines.AddRange(panes.SelectMany(p => p).Select(c => c.Append(c[0]).ToArray()));
            outline = panes.SelectMany(p => p).ToList();
        }
        else
        {
            lines = Strokes(Thin(coarse.Select(v => v > 0.235f).ToArray()), Straight * unit * N / M)
                .Select(l => l.Select(p => (p + new Vector2(0.5f)) * M / N).ToArray()).ToList();
            // Straightened first, then what they close in, so panes and lines agree.
            var free = new bool[M * M];
            Array.Fill(free, true);
            foreach (var l in lines)
            {
                for (int i = 1; i < l.Length; i++) Wall(free, l[i - 1], l[i], 2);
                Wall(free, l[0], l[0], 2.6f);
                Wall(free, l[^1], l[^1], 2.6f);
            }
            var all = new bool[M * M];
            foreach (var part in Parts(free, M, (int)(M * M * 0.002)))
            {
                if (part[0]) continue;                  // the outside
                var full = Grow(Grow(part, M, true), M, true);
                for (int i = 0; i < all.Length; i++) all[i] |= full[i];
                if (Contours(full, 1.6f, false) is { Count: > 0 } p) panes.Add(p);
            }
            outline = Contours(all, 1.6f, false);
            // Mostly loose strokes: the glass would be a part of it only.
            var near = all;                             // the outer lines run right along the edge
            for (int i = 0; i < 3; i++) near = Grow(near, M, true);
            // Strokes joined to the glass, straight or through others, stay; the rest (lettering, specks) goes.
            var kept = lines.Where(l => l.Any(p => near[Math.Clamp((int)p.Y, 0, M - 1) * M + Math.Clamp((int)p.X, 0, M - 1)])).ToList();
            for (int i = 0; i < kept.Count; i++)
                kept.AddRange(lines.Where(l => !kept.Contains(l) && new[] { l[0], l[^1] }.Any(p =>
                    Vector2.Distance(p, kept[i][0]) < 4 || Vector2.Distance(p, kept[i][^1]) < 4)).ToList());
            lines = kept;
            float inside = 0, total = 0;
            foreach (var l in lines)
                for (int i = 1; i < l.Length; i++)
                {
                    float len = Vector2.Distance(l[i - 1], l[i]);
                    var m = (l[i - 1] + l[i]) / 2;
                    total += len;
                    if (near[Math.Clamp((int)m.Y, 0, M - 1) * M + Math.Clamp((int)m.X, 0, M - 1)]) inside += len;
                }
            if (panes.Count > 0 && inside < 0.7f * total) { why = $"open ({inside / total:P0} closed in)"; return null; }
        }
        if (panes.Count == 0) { why = "nothing closed"; return null; }
        if (panes.Count > MaxPanes) { why = $"{panes.Count} panes"; return null; }
        int sides = lines.Sum(l => l.Length - 1);
        if (sides > MaxSides) { why = $"{sides} sides"; return null; }
        if (sides < 5) { why = "too plain"; return null; }

        var pts = outline.SelectMany(c => c).Concat(lines.SelectMany(l => l)).ToList();
        var min = new Vector2(pts.Min(p => p.X), pts.Min(p => p.Y));
        var size = new Vector2(pts.Max(p => p.X), pts.Max(p => p.Y)) - min;
        float area = panes.Sum(p => p.Sum(SignedArea)), box = size.X * size.Y;
        if (MathF.Max(size.X, size.Y) > 3.2f * MathF.Min(size.X, size.Y)) { why = "too long"; return null; }
        if (area < 0.2f * box) { why = $"thin ({area / box:P0} glass)"; return null; }
        if (outline.Where(c => SignedArea(c) > 0).Any(c => SignedArea(c) > 0.93f * box)) { why = "a box"; return null; }

        var facets = panes.SelectMany(p => Facets(p, Facet * unit, rng)).ToList();
        if (facets.Count < 6 || facets.Count > MaxFacets) { why = $"{facets.Count} facets"; return null; }
        float covered = facets.Sum(t => MathF.Abs(Cross(Flat(t[0]), Flat(t[1]), Flat(t[2]))) / 2);
        if (covered < 0.9f * area || covered > 1.1f * area) { why = $"facets cover {covered / area:P0}"; return null; }

        float k = Span / MathF.Max(size.X, size.Y);
        var mid = min + size / 2;
        Vector2[] Place(Vector2[] l) => l.Select(p => (p - mid) * k).ToArray();
        return new Figure
        {
            Panes = panes.Select(p => p.Select(Place).ToArray()).ToArray(),
            Lines = lines.Select(Place).ToArray(),
            Outline = outline.Select(Place).ToArray(),
            Tris = facets.Select(t => t.Select(p => (p - new Vector3(mid, 0)) * k).ToArray()).ToArray(),
        };
    }

    private static Vector2 Flat(Vector3 p) => new(p.X, p.Y);
    private static float Cross(Vector2 a, Vector2 b, Vector2 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    private static float SignedArea(Vector2[] c)
    {
        float s = 0;
        for (int i = 0; i < c.Length; i++) { var a = c[i]; var b = c[(i + 1) % c.Length]; s += a.X * b.Y - b.X * a.Y; }
        return s / 2;
    }

    // ---------------------------------------------------------------- pixels

    /// <summary>The inked part scaled into a square of <paramref name="n"/> with a small margin, averaging; null if blank.</summary>
    private static float[]? Fit(Picture p, int n)
    {
        int x0 = p.W, y0 = p.H, x1 = -1, y1 = -1;
        for (int y = 0; y < p.H; y++)
            for (int x = 0; x < p.W; x++)
                if (p.Ink[y * p.W + x] > 0.235f) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        if (w < 16 || h < 16) return null;
        float k = Math.Max(w, h) / (float)(n - n / 16);
        float ox = (n - w / k) / 2, oy = (n - h / k) / 2;
        var r = new float[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u0 = (x - ox) * k, v0 = (y - oy) * k, sum = 0, weight = 0;
                for (int v = Math.Max(0, (int)MathF.Floor(v0)); v < Math.Min(h, v0 + k); v++)
                    for (int u = Math.Max(0, (int)MathF.Floor(u0)); u < Math.Min(w, u0 + k); u++)
                    {
                        float a = (Math.Min(u + 1, u0 + k) - Math.Max(u, u0)) * (Math.Min(v + 1, v0 + k) - Math.Max(v, v0));
                        if (a <= 0) continue;
                        sum += a * p.Ink[(y0 + v) * p.W + x0 + u];
                        weight += a;
                    }
                if (weight > 0) r[y * n + x] = sum / MathF.Max(weight, k * k * 0.999f);
            }
        return r;
    }

    /// <summary>One pixel wider all round, or narrower.</summary>
    private static bool[] Grow(bool[] a, int n, bool wider)
    {
        var r = new bool[a.Length];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                bool hit = false;
                for (int v = y - 1; v <= y + 1 && !hit; v++)
                    for (int u = x - 1; u <= x + 1 && !hit; u++)
                        hit = (u >= 0 && v >= 0 && u < n && v < n && a[v * n + u]) == wider;
                r[y * n + x] = hit == wider;
            }
        return r;
    }

    /// <summary>The separate areas (joined side to side) of at least <paramref name="least"/> pixels.</summary>
    private static List<bool[]> Parts(bool[] a, int n, int least)
    {
        var seen = new bool[a.Length];
        var r = new List<bool[]>();
        var todo = new Stack<int>();
        for (int s = 0; s < a.Length; s++)
        {
            if (!a[s] || seen[s]) continue;
            var part = new bool[a.Length];
            int count = 0;
            todo.Push(s);
            seen[s] = true;
            while (todo.TryPop(out int i))
            {
                part[i] = true;
                count++;
                int x = i % n;
                if (x > 0) Visit(i - 1);
                if (x < n - 1) Visit(i + 1);
                if (i >= n) Visit(i - n);
                if (i < a.Length - n) Visit(i + n);
            }
            if (count >= least) r.Add(part);
        }
        return r;

        void Visit(int i)
        {
            if (!a[i] || seen[i]) return;
            seen[i] = true;
            todo.Push(i);
        }
    }

    private static void Wall(bool[] free, Vector2 a, Vector2 b, float r)
    {
        for (int y = Math.Max(0, (int)(MathF.Min(a.Y, b.Y) - r)); y <= Math.Min(M - 1, (int)(MathF.Max(a.Y, b.Y) + r)); y++)
            for (int x = Math.Max(0, (int)(MathF.Min(a.X, b.X) - r)); x <= Math.Min(M - 1, (int)(MathF.Max(a.X, b.X) + r)); x++)
                if (ToSegment(new Vector2(x + 0.5f, y + 0.5f), a, b) <= r) free[y * M + x] = false;
    }

    private static float ToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        float l = Vector2.DistanceSquared(a, b);
        float t = l > 0 ? Math.Clamp(Vector2.Dot(p - a, b - a) / l, 0, 1) : 0;
        return Vector2.Distance(p, a + t * (b - a));
    }

    // ---------------------------------------------------------------- lines

    /// <summary>Lines worn down to one pixel wide (Zhang and Suen's thinning).</summary>
    private static HashSet<(int X, int Y)> Thin(bool[] ink)
    {
        var p = new HashSet<(int X, int Y)>();
        for (int i = 0; i < ink.Length; i++) if (ink[i]) p.Add((i % N, i / N));
        var gone = new List<(int, int)>();
        var n = new bool[8];
        for (bool changed = true; changed;)
        {
            changed = false;
            for (int pass = 0; pass < 2; pass++)
            {
                gone.Clear();
                foreach (var (x, y) in p)
                {
                    n[0] = p.Contains((x, y - 1)); n[1] = p.Contains((x + 1, y - 1)); n[2] = p.Contains((x + 1, y)); n[3] = p.Contains((x + 1, y + 1));
                    n[4] = p.Contains((x, y + 1)); n[5] = p.Contains((x - 1, y + 1)); n[6] = p.Contains((x - 1, y)); n[7] = p.Contains((x - 1, y - 1));
                    int count = 0, turns = 0;
                    for (int i = 0; i < 8; i++) { if (n[i]) count++; else if (n[(i + 1) % 8]) turns++; }
                    if (count is < 2 or > 6 || turns != 1) continue;
                    bool ok = pass == 0 ? !(n[0] && n[2] && n[4]) && !(n[2] && n[4] && n[6]) : !(n[0] && n[2] && n[6]) && !(n[0] && n[4] && n[6]);
                    if (ok) gone.Add((x, y));
                }
                foreach (var g in gone) p.Remove(g);
                changed |= gone.Count > 0;
            }
        }
        return p;
    }

    /// <summary>Thinned lines as strokes from crossing to crossing, straightened to within <paramref name="slack"/>.</summary>
    private static List<Vector2[]> Strokes(HashSet<(int X, int Y)> line, float slack)
    {
        var next = line.ToDictionary(p => p, p =>
        {
            var r = new List<(int X, int Y)>(4);
            foreach (var (a, b) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                if (line.Contains((p.X + a, p.Y + b))) r.Add((p.X + a, p.Y + b));
            // Corner to corner only where no side way round exists.
            foreach (var (a, b) in new[] { (1, 1), (1, -1), (-1, 1), (-1, -1) })
                if (line.Contains((p.X + a, p.Y + b)) && !line.Contains((p.X + a, p.Y)) && !line.Contains((p.X, p.Y + b))) r.Add((p.X + a, p.Y + b));
            return r;
        });
        var used = new HashSet<((int, int), (int, int))>();
        bool Use((int, int) a, (int, int) b) => used.Add(a.CompareTo(b) < 0 ? (a, b) : (b, a));
        var strokes = new List<Vector2[]>();
        foreach (bool ends in new[] { true, false })    // then what is left: closed loops
            foreach (var a in line.OrderBy(p => p))
            {
                if (ends && next[a].Count == 2) continue;
                foreach (var b in next[a])
                {
                    if (!Use(a, b)) continue;
                    var way = new List<(int X, int Y)> { a, b };
                    while (next[way[^1]].Count == 2)
                    {
                        var here = way[^1];
                        int i = next[here].FindIndex(q => Use(here, q));
                        if (i < 0) break;
                        way.Add(next[here][i]);
                    }
                    if (way.Count < 4 + 3 * slack && (next[way[0]].Count == 1 || next[way[^1]].Count == 1)) continue;   // a spur
                    var v = way.Select(p => new Vector2(p.X, p.Y)).ToArray();
                    var smooth = v.Select((p, i) => i == 0 || i == v.Length - 1 ? p : (v[i - 1] + p + v[i + 1]) / 3).ToArray();
                    var s = Vector2.Distance(v[0], v[^1]) > 2 ? Simplify(smooth, slack) : SimplifyLoop(smooth[..^1], slack);
                    if (s.Length > 1) strokes.Add(Vector2.Distance(v[0], v[^1]) > 2 ? s : s.Append(s[0]).ToArray());
                }
            }
        return strokes;
    }

    /// <summary>Fewer points, none of those dropped farther than <paramref name="slack"/> off (Douglas and Peucker).</summary>
    private static Vector2[] Simplify(ReadOnlySpan<Vector2> p, float slack)
    {
        if (p.Length < 3) return p.ToArray();
        int at = 0;
        float far = slack;
        for (int i = 1; i < p.Length - 1; i++)
        {
            float d = ToSegment(p[i], p[0], p[^1]);
            if (d > far) { far = d; at = i; }
        }
        if (at == 0) return [p[0], p[^1]];
        return [.. Simplify(p[..(at + 1)], slack)[..^1], .. Simplify(p[at..], slack)];
    }

    private static Vector2[] SimplifyLoop(Vector2[] p, float slack)
    {
        if (p.Length < 3) return p;
        int far = Enumerable.Range(0, p.Length).MaxBy(i => Vector2.DistanceSquared(p[0], p[i]));
        return [.. Simplify(p.AsSpan(0, far + 1), slack)[..^1], .. Simplify((Vector2[])[.. p[far..], p[0]], slack)[..^1]];
    }

    /// <summary>The outline of an area (positive area), then its holes (negative).</summary>
    private static List<Vector2[]> Contours(bool[] a, float slack, bool smooth)
    {
        bool On(int x, int y) => x >= 0 && y >= 0 && x < M && y < M && a[y * M + x];
        var next = new Dictionary<(int X, int Y), List<(int X, int Y)>>();
        void Side((int, int) p, (int, int) q)
        {
            if (!next.TryGetValue(p, out var l)) next[p] = l = new(1);
            l.Add(q);
        }
        for (int y = 0; y < M; y++)
            for (int x = 0; x < M; x++)
            {
                if (!On(x, y)) continue;
                if (!On(x, y - 1)) Side((x, y), (x + 1, y));
                if (!On(x + 1, y)) Side((x + 1, y), (x + 1, y + 1));
                if (!On(x, y + 1)) Side((x + 1, y + 1), (x, y + 1));
                if (!On(x - 1, y)) Side((x, y + 1), (x, y));
            }
        var r = new List<Vector2[]>();
        while (next.Count > 0)
        {
            var start = next.Keys.First();
            var loop = new List<Vector2>();
            var here = start;
            (int X, int Y) dir = (0, 0);
            do
            {
                loop.Add(new Vector2(here.X, here.Y));
                var ways = next[here];
                var h = here;
                var d = dir;
                // Where two corners touch, turn so that the area stays in one piece on its own side.
                var to = ways.Count == 1 || d == (0, 0) ? ways[0] : ways.MaxBy(q => d.X * (q.Y - h.Y) - d.Y * (q.X - h.X));
                ways.Remove(to);
                if (ways.Count == 0) next.Remove(here);
                dir = (to.X - here.X, to.Y - here.Y);
                here = to;
            }
            while (here != start);
            var c = loop.ToArray();
            if (MathF.Abs(SignedArea(c)) < 30) continue;
            if (smooth)
            {
                int n = c.Length;
                var was = c;
                c = was.Select((p, i) => (was[(i + n - 2) % n] + was[(i + n - 1) % n] + p + was[(i + 1) % n] + was[(i + 2) % n]) / 5).ToArray();
            }
            c = SimplifyLoop(c, slack);
            if (c.Length >= 3) r.Add(c);
        }
        return r.OrderByDescending(SignedArea).ToList();
    }

    // ---------------------------------------------------------------- facets

    private static bool Inside(Vector2 p, List<Vector2[]> pane)
    {
        bool r = false;
        foreach (var c in pane)
            for (int i = 0; i < c.Length; i++)
            {
                Vector2 a = c[i], b = c[(i + 1) % c.Length];
                if (a.Y > p.Y != b.Y > p.Y && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) r = !r;
            }
        return r;
    }

    private static float ToEdge(Vector2 p, List<Vector2[]> pane) =>
        pane.Min(c => Enumerable.Range(0, c.Length).Min(i => ToSegment(p, c[i], c[(i + 1) % c.Length])));

    /// <summary>A pane as triangles of about one size: its sides, and points inside raised off them.</summary>
    private static List<Vector3[]> Facets(List<Vector2[]> pane, float step, Random rng)
    {
        float Rand(float a, float b) => a + (float)rng.NextDouble() * (b - a);
        var p = new List<Vector3>();
        foreach (var c in pane)
            for (int i = 0; i < c.Length; i++)
            {
                Vector2 a = c[i], b = c[(i + 1) % c.Length];
                int n = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b) / step / 1.2f));
                for (int j = 0; j < n; j++) p.Add(new Vector3(Vector2.Lerp(a, b, (float)j / n) + new Vector2(Rand(-0.01f, 0.01f), Rand(-0.01f, 0.01f)), 0));
            }
        float x0 = pane[0].Min(q => q.X), x1 = pane[0].Max(q => q.X), y1 = pane[0].Max(q => q.Y);
        int row = 0;
        for (float y = pane[0].Min(q => q.Y); y < y1; y += step * 0.87f, row++)
            for (float x = x0 + row % 2 * step / 2; x < x1; x += step)
            {
                var q = new Vector2(x + Rand(-0.22f, 0.22f) * step, y + Rand(-0.22f, 0.22f) * step);
                if (!Inside(q, pane)) continue;
                float d = ToEdge(q, pane);
                if (d > 0.38f * step) p.Add(new Vector3(q, MathF.Min(d, step) * 0.55f * Rand(0.75f, 1.25f)));
            }
        var r = new List<Vector3[]>();
        foreach (var (a, b, c) in Delaunay(p.Select(q => ((double)q.X, (double)q.Y)).ToList()))
        {
            var t = new[] { p[a], p[b], p[c] };
            if (MathF.Abs(Cross(Flat(t[0]), Flat(t[1]), Flat(t[2]))) >= 0.5f && Inside(Flat((t[0] + t[1] + t[2]) / 3), pane)) r.Add(t);
        }
        return r;
    }

    /// <summary>Delaunay triangles over the points, added one at a time (Bowyer and Watson).</summary>
    private static IEnumerable<(int, int, int)> Delaunay(List<(double X, double Y)> p)
    {
        const double Far = 1e4;
        int n = p.Count;
        var q = new List<(double X, double Y)>(p) { (-Far, -Far), (3 * Far, -Far), (-Far, 3 * Far) };
        (double X, double Y, double R) Circle(int i, int j, int k)
        {
            var (a, b, c) = (q[i], q[j], q[k]);
            double d = 2 * ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X));
            if (Math.Abs(d) < 1e-9) return (0, 0, double.MaxValue);
            double bx = b.X - a.X, by = b.Y - a.Y, cx = c.X - a.X, cy = c.Y - a.Y, bb = bx * bx + by * by, cc = cx * cx + cy * cy;
            double x = (cy * bb - by * cc) / d, y = (bx * cc - cx * bb) / d;
            return (a.X + x, a.Y + y, x * x + y * y);
        }
        var tris = new List<(int A, int B, int C, (double X, double Y, double R) O)> { (n, n + 1, n + 2, Circle(n, n + 1, n + 2)) };
        var sides = new Dictionary<(int, int), int>();
        for (int i = 0; i < n; i++)
        {
            sides.Clear();
            void Side(int a, int b)
            {
                var k = a < b ? (a, b) : (b, a);
                sides[k] = sides.GetValueOrDefault(k) + 1;
            }
            var at = q[i];
            tris.RemoveAll(t =>
            {
                double dx = at.X - t.O.X, dy = at.Y - t.O.Y;
                if (dx * dx + dy * dy >= t.O.R) return false;
                Side(t.A, t.B); Side(t.B, t.C); Side(t.C, t.A);
                return true;
            });
            foreach (var ((a, b), count) in sides)
                if (count == 1) tris.Add((a, b, i, Circle(a, b, i)));
        }
        return tris.Where(t => t.A < n && t.B < n && t.C < n).Select(t => (t.A, t.B, t.C)).ToList();
    }
}
