namespace DeskShardling;

/// <summary>Axis-aligned rectangle in scene DIPs (value equality, like the WPF type it replaces).</summary>
public readonly record struct Rect(double X, double Y, double Width, double Height)
{
    public double Left => X;
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public bool IntersectsWith(Rect o) => o.Left < Right && Left < o.Right && o.Top < Bottom && Top < o.Bottom;
    public bool Contains(Rect o) => Left <= o.Left && Top <= o.Top && o.Right <= Right && o.Bottom <= Bottom;
}

/// <summary>Grows to hold what is added to it.</summary>
internal sealed class Box
{
    private System.Numerics.Vector2 _min = new(float.MaxValue), _max = new(float.MinValue);

    public void Add(System.Numerics.Vector2 p, float radius)
    {
        var r = new System.Numerics.Vector2(radius);
        _min = System.Numerics.Vector2.Min(_min, p - r);
        _max = System.Numerics.Vector2.Max(_max, p + r);
    }

    public Rect ToRect() => new(_min.X, _min.Y, _max.X - _min.X, _max.Y - _min.Y);
}

/// <summary>Rectangle in device pixels.</summary>
public readonly record struct Int32Rect(int X, int Y, int Width, int Height);

/// <summary>Opaque colour, 0..255 per channel.</summary>
public readonly record struct Rgb(byte R, byte G, byte B);

public static class Hull
{
    /// <summary>Convex hull of points (x, y; z ignored), counter-clockwise, by monotone chain.</summary>
    public static List<System.Numerics.Vector2> Of(IEnumerable<System.Numerics.Vector3> points)
    {
        var p = points.Select(v => new System.Numerics.Vector2(v.X, v.Y))
                      .OrderBy(v => v.X).ThenBy(v => v.Y).ToList();
        if (p.Count < 3) return p;
        static float Cross(System.Numerics.Vector2 o, System.Numerics.Vector2 a, System.Numerics.Vector2 b) =>
            (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var h = new List<System.Numerics.Vector2>(p.Count + 1);
        foreach (var pass in new[] { p, Enumerable.Reverse(p).ToList() })
        {
            int start = h.Count;
            foreach (var v in pass)
            {
                while (h.Count >= start + 2 && Cross(h[^2], h[^1], v) <= 0) h.RemoveAt(h.Count - 1);
                h.Add(v);
            }
            h.RemoveAt(h.Count - 1);                    // the last point starts the other chain
        }
        return h;
    }
}
