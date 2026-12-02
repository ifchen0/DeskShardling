using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeskShardling;

/// <summary>
/// Renders the cube, with the same drawing code as the toy, to PNGs and a multi-size .ico.
/// Run with <c>--export-icon &lt;dir&gt;</c> after changing the look.
/// </summary>
internal static class IconExport
{
    private static readonly int[] IcoSizes = { 16, 24, 32, 48, 64, 256 };
    private const float Level = 0.55f;               // a fill that shows both glass and liquid

    public static void Run(string dir)
    {
        Directory.CreateDirectory(dir);
        var pngs = IcoSizes.Select(s => (size: s, png: Render(s))).ToList();
        foreach (var (size, png) in pngs)
            if (size == 256) File.WriteAllBytes(Path.Combine(dir, "icon.png"), png);
        File.WriteAllBytes(Path.Combine(dir, "DeskShardling.ico"), BuildIco(pngs));
    }

    private static byte[] Render(int size)
    {
        var scene = new ToyScene { P = Vector2.Zero };
        scene.SetLevelNow(Level);
        scene.Step(1e-3); // settle shard poses onto the body

        // The cube's projection spans about 1.75 edges in its default pose; leave a small margin.
        double scale = size * 0.9 / (ToyScene.Edge * 1.75);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            // Dark rounded tile: the glass is drawn for a dark desktop and washes out on light backgrounds.
            var bg = new SolidColorBrush(Color.FromRgb(28, 32, 38));
            bg.Freeze();
            double r = size * 0.2;
            dc.DrawRoundedRectangle(bg, null, new Rect(0, 0, size, size), r, r);
            dc.PushTransform(new TranslateTransform(size / 2.0, size / 2.0));
            dc.PushTransform(new ScaleTransform(scale, scale));
            scene.Draw(dc);
        }

        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>ICO container with PNG-compressed entries (supported since Windows Vista).</summary>
    private static byte[] BuildIco(List<(int size, byte[] png)> images)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((ushort)0);                  // reserved
        w.Write((ushort)1);                  // type: icon
        w.Write((ushort)images.Count);
        int offset = 6 + 16 * images.Count;
        foreach (var (size, png) in images)
        {
            w.Write((byte)(size >= 256 ? 0 : size)); // 0 means 256
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0);                // palette colours
            w.Write((byte)0);                // reserved
            w.Write((ushort)1);              // colour planes
            w.Write((ushort)32);             // bits per pixel
            w.Write(png.Length);
            w.Write(offset);
            offset += png.Length;
        }
        foreach (var (_, png) in images) w.Write(png);
        return ms.ToArray();
    }
}
