using System.Runtime.InteropServices;

namespace DeskShardling;

/// <summary>
/// Copy of a screen region used to judge how visually busy a spot is, i.e. whether there is
/// text, icons or other UI drawn there. Stored at half resolution (each pixel the average of a
/// 2x2 block: thin text still shows), and the pixel buffer is reused between captures, since a
/// full virtual screen is tens of megabytes. Coordinates in the API stay in screen pixels.
/// </summary>
internal sealed class ScreenCapture
{
    private const int Step = 2;                         // screen pixels per stored pixel, each axis
    private int[] _px = Array.Empty<int>();
    private int _w;                                     // stored width
    public Int32Rect Area { get; private set; }

    /// <summary>Capture <paramref name="area"/>, reusing <paramref name="reuse"/>'s buffer when given.</summary>
    public static ScreenCapture? Grab(Int32Rect area, ScreenCapture? reuse = null)
    {
        if (area.Width <= 0 || area.Height <= 0) return null;
        int w = (area.Width + Step - 1) / Step, h = (area.Height + Step - 1) / Step;

        IntPtr screen = GetDC(IntPtr.Zero), mem = IntPtr.Zero, bmp = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            mem = CreateCompatibleDC(screen);
            var bmi = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // top-down rows
                biPlanes = 1,
                biBitCount = 32,
            };
            bmp = CreateDIBSection(mem, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (bmp == IntPtr.Zero) return null;
            old = SelectObject(mem, bmp);
            SetStretchBltMode(mem, HALFTONE);           // average the source pixels, don't drop them
            SetBrushOrgEx(mem, 0, 0, IntPtr.Zero);
            if (!StretchBlt(mem, 0, 0, w, h, screen, area.X, area.Y, w * Step, h * Step, SRCCOPY)) return null;

            var cap = reuse ?? new ScreenCapture();
            if (cap._px.Length != w * h) cap._px = new int[w * h];
            Marshal.Copy(bits, cap._px, 0, w * h);
            cap._w = w;
            cap.Area = area;
            return cap;
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(mem, old);
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            if (mem != IntPtr.Zero) DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>
    /// Fraction of pixels in the square (screen pixels) whose colour differs noticeably
    /// from the square's average colour, skipping a circular hole around the center.
    /// A flat background scores near 0; text or icons push it up. Returns 1 if too little is visible.
    /// </summary>
    public float Busyness(double cx, double cy, double half, double hole)
    {
        int x0 = Math.Max(Area.X, (int)(cx - half)), x1 = Math.Min(Area.X + Area.Width, (int)(cx + half));
        int y0 = Math.Max(Area.Y, (int)(cy - half)), y1 = Math.Min(Area.Y + Area.Height, (int)(cy + half));
        double hole2 = hole * hole;

        long sr = 0, sg = 0, sb = 0;
        int n = 0;
        for (int y = Snap(y0, Area.Y); y < y1; y += Step)
            for (int x = Snap(x0, Area.X); x < x1; x += Step)
                if (Outside(x, y))
                {
                    int c = Pixel(x, y);
                    sr += (c >> 16) & 0xFF; sg += (c >> 8) & 0xFF; sb += c & 0xFF; n++;
                }
        if (n < 12) return 1;

        // A pixel "stands out" when its colour (not just brightness) is far from the average.
        int mr = (int)(sr / n), mg = (int)(sg / n), mb = (int)(sb / n), odd = 0;
        for (int y = Snap(y0, Area.Y); y < y1; y += Step)
            for (int x = Snap(x0, Area.X); x < x1; x += Step)
                if (Outside(x, y))
                {
                    int c = Pixel(x, y);
                    int d = Math.Abs(((c >> 16) & 0xFF) - mr) + Math.Abs(((c >> 8) & 0xFF) - mg) + Math.Abs((c & 0xFF) - mb);
                    if (d > 30) odd++;
                }
        return (float)odd / n;

        bool Outside(int x, int y) => (x - cx) * (x - cx) + (y - cy) * (y - cy) > hole2;
    }

    /// <summary>
    /// Fraction of pixels in the same square (and outside the same hole) whose colour differs
    /// between this capture and <paramref name="earlier"/>: animated or scrolling content.
    /// </summary>
    public float Changed(ScreenCapture earlier, double cx, double cy, double half, double hole)
    {
        if (earlier.Area != Area) return 1;
        int x0 = Math.Max(Area.X, (int)(cx - half)), x1 = Math.Min(Area.X + Area.Width, (int)(cx + half));
        int y0 = Math.Max(Area.Y, (int)(cy - half)), y1 = Math.Min(Area.Y + Area.Height, (int)(cy + half));
        double hole2 = hole * hole;

        int n = 0, odd = 0;
        for (int y = Snap(y0, Area.Y); y < y1; y += Step)
            for (int x = Snap(x0, Area.X); x < x1; x += Step)
            {
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= hole2) continue;
                int a = Pixel(x, y), b = earlier.Pixel(x, y);
                int d = Math.Abs(((a >> 16) & 0xFF) - ((b >> 16) & 0xFF)) +
                        Math.Abs(((a >> 8) & 0xFF) - ((b >> 8) & 0xFF)) + Math.Abs((a & 0xFF) - (b & 0xFF));
                if (d > 30) odd++;
                n++;
            }
        return n < 12 ? 1 : (float)odd / n;
    }

    /// <summary>
    /// The main colour in the square (screen pixels) outside a circular hole: pixels are grouped by
    /// colour (each channel cut to 8 levels), and the biggest group's average is returned. Null when
    /// that group holds less than <paramref name="minShare"/> of the pixels (no clear main colour).
    /// Text and small icons are a minority, so they drop out instead of greying an average.
    /// </summary>
    public Rgb? Dominant(double cx, double cy, double half, double hole, float minShare) =>
        MainColour(cx, cy, half, hole) is { } main && main.Share >= minShare ? main.Colour : null;

    /// <summary>
    /// Fraction of the same pixels outside that biggest colour group. Unlike <see cref="Busyness"/> it stays
    /// moderate for a square of two flat colours, whose average is neither.
    /// </summary>
    public float Clutter(double cx, double cy, double half, double hole) =>
        MainColour(cx, cy, half, hole) is { } main ? 1 - main.Share : 1;

    private (Rgb Colour, float Share)? MainColour(double cx, double cy, double half, double hole)
    {
        int x0 = Math.Max(Area.X, (int)(cx - half)), x1 = Math.Min(Area.X + Area.Width, (int)(cx + half));
        int y0 = Math.Max(Area.Y, (int)(cy - half)), y1 = Math.Min(Area.Y + Area.Height, (int)(cy + half));
        double hole2 = hole * hole;
        var count = new int[512];
        var sum = new long[512 * 3];
        int n = 0;
        for (int y = Snap(y0, Area.Y); y < y1; y += Step)
            for (int x = Snap(x0, Area.X); x < x1; x += Step)
            {
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= hole2) continue;
                int c = Pixel(x, y), r = (c >> 16) & 0xFF, g = (c >> 8) & 0xFF, b = c & 0xFF;
                int k = (r >> 5) << 6 | (g >> 5) << 3 | (b >> 5);
                count[k]++;
                sum[k * 3] += r; sum[k * 3 + 1] += g; sum[k * 3 + 2] += b;
                n++;
            }
        if (n < 12) return null;
        int best = 0;
        for (int k = 1; k < 512; k++) if (count[k] > count[best]) best = k;
        int m = count[best];
        return (new Rgb((byte)(sum[best * 3] / m), (byte)(sum[best * 3 + 1] / m), (byte)(sum[best * 3 + 2] / m)), (float)m / n);
    }

    private int Pixel(int x, int y) => _px[(y - Area.Y) / Step * _w + (x - Area.X) / Step];

    /// <summary>First coordinate at or after <paramref name="v"/> that lands on a stored pixel.</summary>
    private static int Snap(int v, int origin) => origin + (v - origin + Step - 1) / Step * Step;

    private const int SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage,
                                                  out IntPtr bits, IntPtr section, uint offset);
    private const int HALFTONE = 4;
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr prev);
    [DllImport("gdi32.dll")]
    private static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, int rop);
}
