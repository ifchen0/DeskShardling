using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace DeskShardling;

/// <summary>
/// One-shot copy of a screen region (physical pixels, BGRA) used to judge how visually
/// busy a spot is, i.e. whether there is text, icons or other UI drawn there.
/// </summary>
internal sealed class ScreenCapture
{
    private readonly int[] _px;
    public Int32Rect Area { get; }

    private ScreenCapture(Int32Rect area, int[] px) { Area = area; _px = px; }

    public static ScreenCapture? Grab(Int32Rect area)
    {
        if (area.Width <= 0 || area.Height <= 0) return null;

        IntPtr screen = GetDC(IntPtr.Zero), mem = IntPtr.Zero, bmp = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            mem = CreateCompatibleDC(screen);
            var bmi = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = area.Width,
                biHeight = -area.Height, // top-down rows
                biPlanes = 1,
                biBitCount = 32,
            };
            bmp = CreateDIBSection(mem, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (bmp == IntPtr.Zero) return null;
            old = SelectObject(mem, bmp);
            if (!BitBlt(mem, 0, 0, area.Width, area.Height, screen, area.X, area.Y, SRCCOPY)) return null;

            var px = new int[area.Width * area.Height];
            Marshal.Copy(bits, px, 0, px.Length);
            return new ScreenCapture(area, px);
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
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
                if (Outside(x, y))
                {
                    int c = Pixel(x, y);
                    sr += (c >> 16) & 0xFF; sg += (c >> 8) & 0xFF; sb += c & 0xFF; n++;
                }
        if (n < 50) return 1;

        // A pixel "stands out" when its colour (not just brightness) is far from the average.
        int mr = (int)(sr / n), mg = (int)(sg / n), mb = (int)(sb / n), odd = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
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
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= hole2) continue;
                int a = Pixel(x, y), b = earlier.Pixel(x, y);
                int d = Math.Abs(((a >> 16) & 0xFF) - ((b >> 16) & 0xFF)) +
                        Math.Abs(((a >> 8) & 0xFF) - ((b >> 8) & 0xFF)) + Math.Abs((a & 0xFF) - (b & 0xFF));
                if (d > 30) odd++;
                n++;
            }
        return n < 50 ? 1 : (float)odd / n;
    }

    private int Pixel(int x, int y) => _px[(y - Area.Y) * Area.Width + (x - Area.X)];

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
    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
}
