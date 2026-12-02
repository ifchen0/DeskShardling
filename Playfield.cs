using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows;

namespace DeskShardling;

/// <summary>
/// The space the toy may move in: the union of the monitors' work areas (scene DIPs).
/// Walls are the outer boundary of that union; edges shared by neighbouring monitors are open.
/// </summary>
public sealed class Playfield
{
    private const double Eps = 0.5;

    /// <summary>Work areas, primary monitor first.</summary>
    public IReadOnlyList<Rect> Areas { get; }
    public Rect Primary => Areas[0];

    /// <param name="snap">Gaps up to this size between facing monitor edges are closed.</param>
    public Playfield(IEnumerable<Rect> areas, double snap = 8)
    {
        var a = areas.Where(r => r.Width > 0 && r.Height > 0).ToArray();
        if (a.Length == 0) throw new ArgumentException("No areas.", nameof(areas));

        // Monitors that almost touch (a few pixels apart) should still connect.
        for (int i = 0; i < a.Length; i++)
            for (int j = 0; j < a.Length; j++)
            {
                if (i == j) continue;
                Rect p = a[i], q = a[j];
                if (Overlap(p.Left, p.Right, q.Left, q.Right) > 0 && q.Top > p.Bottom && q.Top - p.Bottom <= snap)
                    a[j] = new Rect(q.Left, p.Bottom, q.Width, q.Bottom - p.Bottom);
                else if (Overlap(p.Top, p.Bottom, q.Top, q.Bottom) > 0 && q.Left > p.Right && q.Left - p.Right <= snap)
                    a[j] = new Rect(p.Right, q.Top, q.Right - p.Right, q.Height);
            }
        Areas = a;
    }

    private static double Overlap(double a0, double a1, double b0, double b1) => Math.Min(a1, b1) - Math.Max(a0, b0);

    public int AreaIndexAt(Vector2 p)
    {
        for (int i = 0; i < Areas.Count; i++)
        {
            var a = Areas[i];
            if (p.X >= a.Left - Eps && p.X <= a.Right + Eps && p.Y >= a.Top - Eps && p.Y <= a.Bottom + Eps) return i;
        }
        return -1;
    }

    public int NearestArea(Vector2 p)
    {
        int best = 0;
        double bestD = double.MaxValue;
        for (int i = 0; i < Areas.Count; i++)
        {
            var a = Areas[i];
            double dx = Math.Max(Math.Max(a.Left - p.X, p.X - a.Right), 0);
            double dy = Math.Max(Math.Max(a.Top - p.Y, p.Y - a.Bottom), 0);
            double d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    /// <summary>Index of the area the point is in, or the nearest one.</summary>
    public int AreaFor(Vector2 p) => AreaIndexAt(p) is var i and >= 0 ? i : NearestArea(p);

    /// <summary>
    /// Keep a disc of radius <paramref name="r"/> inside the playfield.
    /// Returns the corrected center and the wall normals hit (+1/-1 per axis, 0 if none).
    /// </summary>
    public (Vector2 p, int nx, int ny) Confine(Vector2 p, float r)
    {
        int i = AreaIndexAt(p);
        if (i < 0)
        {
            // Center drifted into a gap between monitors: pull it back into the nearest one.
            var n = Areas[NearestArea(p)];
            var q = ClampInto(n, p, r);
            return (q, Math.Sign(q.X - p.X), Math.Sign(q.Y - p.Y));
        }

        var a = Areas[i];
        int nx = 0, ny = 0;
        if (p.X - r < a.Left && !Open(i, -1, 0, p, r)) { p.X = (float)a.Left + r; nx = 1; }
        if (p.X + r > a.Right && !Open(i, 1, 0, p, r)) { p.X = (float)a.Right - r; nx = -1; }
        if (p.Y - r < a.Top && !Open(i, 0, -1, p, r)) { p.Y = (float)a.Top + r; ny = 1; }
        if (p.Y + r > a.Bottom && !Open(i, 0, 1, p, r)) { p.Y = (float)a.Bottom - r; ny = -1; }
        return (p, nx, ny);
    }

    /// <summary>
    /// Waypoints for moving a disc of radius <paramref name="r"/> from one point to another without
    /// cutting through gaps between monitors: straight within a monitor, crossing into the next one
    /// through the edge they share. Ends with <paramref name="to"/>. Null if no passage is wide enough.
    /// </summary>
    public List<Vector2>? Route(Vector2 from, Vector2 to, float r)
    {
        int start = AreaFor(from), goal = AreaFor(to);
        if (start == goal) return new List<Vector2> { to };

        // Breadth-first search over monitors connected by a wide-enough shared edge.
        var prev = new int[Areas.Count];
        Array.Fill(prev, -2);
        prev[start] = -1;
        var queue = new Queue<int>();
        queue.Enqueue(start);
        while (queue.Count > 0 && prev[goal] == -2)
        {
            int i = queue.Dequeue();
            for (int j = 0; j < Areas.Count; j++)
                if (prev[j] == -2 && Portal(i, j, r) != null) { prev[j] = i; queue.Enqueue(j); }
        }
        if (prev[goal] == -2) return null;

        var hops = new List<int>();
        for (int k = goal; k != -1; k = prev[k]) hops.Add(k);
        hops.Reverse();

        // Cross each shared edge at the point closest to where we are coming from, straight across:
        // stop just before it (disc fully in this monitor), then just past it (fully in the next).
        // Cutting diagonally near a corner could clip a wall.
        var path = new List<Vector2>();
        var cur = from;
        for (int h = 0; h + 1 < hops.Count; h++)
        {
            var (a, b) = Portal(hops[h], hops[h + 1], r)!.Value;
            var cross = Vector2.Clamp(cur, Vector2.Min(a, b), Vector2.Max(a, b));
            path.Add(ClampInto(Areas[hops[h]], cross, r));
            cur = ClampInto(Areas[hops[h + 1]], cross, r);
            path.Add(cur);
        }
        path.Add(to);
        return path;
    }

    /// <summary>
    /// The segment of centre positions through which a disc can pass from area i into area j,
    /// or null if they don't share an edge at least as long as the disc's diameter.
    /// </summary>
    private (Vector2 a, Vector2 b)? Portal(int i, int j, float r)
    {
        if (i == j) return null;
        Rect p = Areas[i], q = Areas[j];
        float y0 = (float)Math.Max(p.Top, q.Top) + r, y1 = (float)Math.Min(p.Bottom, q.Bottom) - r;
        float x0 = (float)Math.Max(p.Left, q.Left) + r, x1 = (float)Math.Min(p.Right, q.Right) - r;
        if (Math.Abs(p.Right - q.Left) <= Eps && y0 <= y1) return (new((float)p.Right, y0), new((float)p.Right, y1));
        if (Math.Abs(p.Left - q.Right) <= Eps && y0 <= y1) return (new((float)p.Left, y0), new((float)p.Left, y1));
        if (Math.Abs(p.Bottom - q.Top) <= Eps && x0 <= x1) return (new(x0, (float)p.Bottom), new(x1, (float)p.Bottom));
        if (Math.Abs(p.Top - q.Bottom) <= Eps && x0 <= x1) return (new(x0, (float)p.Top), new(x1, (float)p.Top));
        return null;
    }

    private static Vector2 ClampInto(Rect a, Vector2 p, float r)
    {
        float x0 = (float)a.Left + r, x1 = (float)a.Right - r, y0 = (float)a.Top + r, y1 = (float)a.Bottom - r;
        return new Vector2(x0 <= x1 ? Math.Clamp(p.X, x0, x1) : (float)(a.Left + a.Width / 2),
                           y0 <= y1 ? Math.Clamp(p.Y, y0, y1) : (float)(a.Top + a.Height / 2));
    }

    /// <summary>
    /// Whether the disc can pass through the given side of area <paramref name="i"/>:
    /// another area must continue past that side along the disc's whole width.
    /// </summary>
    private bool Open(int i, int sx, int sy, Vector2 p, float r)
    {
        var a = Areas[i];
        for (int j = 0; j < Areas.Count; j++)
        {
            if (j == i) continue;
            var b = Areas[j];
            bool covers = sx != 0
                ? b.Top <= p.Y - r + Eps && b.Bottom >= p.Y + r - Eps
                : b.Left <= p.X - r + Eps && b.Right >= p.X + r - Eps;
            if (!covers) continue;
            if (sx < 0 && b.Left < a.Left && b.Right >= a.Left - Eps) return true;
            if (sx > 0 && b.Right > a.Right && b.Left <= a.Right + Eps) return true;
            if (sy < 0 && b.Top < a.Top && b.Bottom >= a.Top - Eps) return true;
            if (sy > 0 && b.Bottom > a.Bottom && b.Top <= a.Bottom + Eps) return true;
        }
        return false;
    }
}
