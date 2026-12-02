namespace DeskShardling;

/// <summary>Axis-aligned rectangle in scene DIPs (value equality, like the WPF type it replaces).</summary>
public readonly record struct Rect(double X, double Y, double Width, double Height)
{
    public double Left => X;
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public bool IntersectsWith(Rect o) => o.Left < Right && Left < o.Right && o.Top < Bottom && Top < o.Bottom;
}

/// <summary>Rectangle in device pixels.</summary>
public readonly record struct Int32Rect(int X, int Y, int Width, int Height);

/// <summary>Opaque colour, 0..255 per channel.</summary>
public readonly record struct Rgb(byte R, byte G, byte B);
