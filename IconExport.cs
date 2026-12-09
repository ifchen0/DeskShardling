using System.IO;
using System.IO.Compression;
using System.Numerics;
using Vortice.Direct2D1;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.WIC;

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
        float scale = size * 0.9f / (ToyScene.Edge * 1.75f);

        using var wic = new IWICImagingFactory();
        using var bmp = wic.CreateBitmap((uint)size, (uint)size, PixelFormat.Format32bppPBGRA, BitmapCreateCacheOption.CacheOnLoad);
        using var d2d = D2D1.D2D1CreateFactory<ID2D1Factory>();
        using var rt = d2d.CreateWicBitmapRenderTarget(bmp, new RenderTargetProperties(
            new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied)));
        using (var renderer = new Renderer(d2d, rt))
        {
            rt.BeginDraw();
            rt.Clear(new Color4(0, 0, 0, 0));
            // Dark rounded tile: the glass is drawn for a dark desktop and washes out on light backgrounds.
            renderer.FillRoundedRect(Vector2.Zero, new Vector2(size), size * 0.2f, new Rgb(28, 32, 38));
            rt.Transform = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(size / 2f, size / 2f);
            scene.Draw(renderer);
            rt.EndDraw();
        }

        var px = new byte[size * size * 4];
        bmp.CopyPixels((uint)(size * 4), px);
        return EncodePng(size, px);
    }

    /// <summary>Minimal PNG writer: 8-bit RGBA, no filtering, from premultiplied BGRA pixels.</summary>
    private static byte[] EncodePng(int size, byte[] pbgra) => EncodePng(size, size, pbgra);

    internal static byte[] EncodePng(int width, int height, byte[] pbgra)
    {
        var raw = new MemoryStream();
        for (int y = 0; y < height; y++)
        {
            raw.WriteByte(0); // filter: none
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                byte b = pbgra[i], g = pbgra[i + 1], r = pbgra[i + 2], a = pbgra[i + 3];
                byte U(byte c) => a == 0 ? (byte)0 : (byte)Math.Min(255, c * 255 / a);
                raw.WriteByte(U(r)); raw.WriteByte(U(g)); raw.WriteByte(U(b)); raw.WriteByte(a);
            }
        }
        var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true)) raw.WriteTo(zs);

        var png = new MemoryStream();
        png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var ihdr = new byte[13];
        WriteBE(ihdr, 0, width); WriteBE(ihdr, 4, height);
        ihdr[8] = 8; ihdr[9] = 6; // 8 bits, RGBA
        Chunk(png, "IHDR", ihdr);
        Chunk(png, "IDAT", z.ToArray());
        Chunk(png, "IEND", Array.Empty<byte>());
        return png.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; WriteBE(len, 0, data.Length); s.Write(len);
        var body = new byte[4 + data.Length];
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(body, 0);
        data.CopyTo(body, 4);
        s.Write(body);
        var crc = new byte[4]; WriteBE(crc, 0, (int)Crc32(body)); s.Write(crc);
    }

    private static void WriteBE(byte[] b, int at, int v)
    {
        b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v;
    }

    private static uint Crc32(byte[] data)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte d in data)
        {
            c ^= d;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return ~c;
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
