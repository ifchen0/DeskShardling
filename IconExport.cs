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
    private static readonly int[] IcoSizes = { 16, 20, 24, 30, 32, 40, 48, 64, 256 }; // 20/30/40: 125% scaling, unscaled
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

        // No backdrop tile: it blended into a dark taskbar and made the cube look small. The cube fills
        // the icon instead, with a narrowed dark rim so it still reads on light backgrounds without clipping.
        float scale = size * 1.02f / (ToyScene.Edge * 1.75f);

        using var wic = new IWICImagingFactory();
        using var bmp = wic.CreateBitmap((uint)size, (uint)size, PixelFormat.Format32bppPBGRA, BitmapCreateCacheOption.CacheOnLoad);
        using var d2d = D2D1.D2D1CreateFactory<ID2D1Factory>();
        using var rt = d2d.CreateWicBitmapRenderTarget(bmp, new RenderTargetProperties(
            new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied)));
        using (var renderer = new Renderer(d2d, rt) { RimScale = 0.5f })
        {
            rt.BeginDraw();
            rt.Clear(new Color4(0, 0, 0, 0));
            if (size <= SimpleMax) DrawSimple(renderer, size);
            else
            {
                rt.Transform = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(size / 2f, size / 2f);
                scene.Draw(renderer);
            }
            rt.EndDraw();
        }

        var px = new byte[size * size * 4];
        bmp.CopyPixels((uint)(size * 4), px);
        return EncodePng(size, px);
    }

    // Up to this size the toy's own drawing turns to mush: back edges, glints and the soft rim
    // blur into grey lines. Smaller icons get a flat redraw: front edges only, thick lines, flat liquid.
    private const int SimpleMax = 40;

    private static void DrawSimple(Renderer r, int size)
    {
        var q = ToyScene.RestQ;
        Vector3 W(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), q);
        var faces = new (Vector3 N, Vector3[] P)[]
        {
            (Vector3.UnitX,  new[] { W(1, -1, -1), W(1, 1, -1), W(1, 1, 1), W(1, -1, 1) }),
            (-Vector3.UnitX, new[] { W(-1, -1, -1), W(-1, -1, 1), W(-1, 1, 1), W(-1, 1, -1) }),
            (Vector3.UnitY,  new[] { W(-1, 1, -1), W(-1, 1, 1), W(1, 1, 1), W(1, 1, -1) }),
            (-Vector3.UnitY, new[] { W(-1, -1, -1), W(1, -1, -1), W(1, -1, 1), W(-1, -1, 1) }),
            (Vector3.UnitZ,  new[] { W(-1, -1, 1), W(1, -1, 1), W(1, 1, 1), W(-1, 1, 1) }),
            (-Vector3.UnitZ, new[] { W(-1, -1, -1), W(-1, 1, -1), W(1, 1, -1), W(1, -1, -1) }),
        };
        var front = faces.Where(f => Vector3.Transform(f.N, q).Z > 0).ToList();

        // Fit the silhouette into the icon, leaving room for the outline.
        var all = faces.SelectMany(f => f.P).ToList();
        float minX = all.Min(p => p.X), maxX = all.Max(p => p.X), minY = all.Min(p => p.Y), maxY = all.Max(p => p.Y);
        float lw = MathF.Max(1.25f, size * 0.055f), pad = lw * 0.5f + 1;
        float k = (size - 2 * pad) / MathF.Max(maxX - minX, maxY - minY);
        var mid = new Vector3((minX + maxX) / 2, (minY + maxY) / 2, 0);
        Vector3 S(Vector3 w) => (w - mid) * k + new Vector3(size / 2f, size / 2f, 0);

        // Liquid: everything below a level plane (screen y grows downward).
        float level = minY + (maxY - minY) * 0.45f;
        static List<Vector3> Below(IReadOnlyList<Vector3> poly, float y)
        {
            var o = new List<Vector3>();
            for (int i = 0; i < poly.Count; i++)
            {
                var a = poly[i]; var b = poly[(i + 1) % poly.Count];
                bool ina = a.Y >= y, inb = b.Y >= y;
                if (ina) o.Add(a);
                if (ina != inb) o.Add(Vector3.Lerp(a, b, (y - a.Y) / (b.Y - a.Y)));
            }
            return o;
        }
        var dark = new Rgb(12, 16, 22);
        var white = new Rgb(255, 255, 255);
        var hull = Hull.Of(front.SelectMany(f => f.P).Select(S)).Select(v => new Vector3(v, 0)).ToList();

        for (int i = 0; i < hull.Count; i++) r.Line(hull[i], hull[(i + 1) % hull.Count], dark, 0.45f, lw + 1.5f, roundCaps: true);                       // thin dark rim for light backgrounds
        r.FillPolygon(hull, new Rgb(200, 225, 240), 0.22f);               // glass
        foreach (var f in front)
        {
            float shade = Vector3.Transform(f.N, q).X > 0.3f ? 0.8f : 1f; // the side face a little darker
            var liq = Below(f.P, level);
            if (liq.Count >= 3)
                r.FillPolygon(liq.Select(S).ToList(), new Rgb((byte)(40 * shade), (byte)(90 * shade), (byte)(140 * shade)), 1);
        }
        // The liquid surface is edge-on from the front: show it as a bright waterline.
        foreach (var f in front)
        {
            var cut = new List<Vector3>();
            for (int i = 0; i < 4; i++)
            {
                var a = f.P[i]; var b = f.P[(i + 1) % 4];
                if ((a.Y - level) * (b.Y - level) < 0) cut.Add(Vector3.Lerp(a, b, (level - a.Y) / (b.Y - a.Y)));
            }
            if (cut.Count == 2) r.Line(S(cut[0]), S(cut[1]), new Rgb(130, 200, 240), 1, lw * 0.8f);
        }
        foreach (var f in front)
            for (int i = 0; i < 4; i++) r.Line(S(f.P[i]), S(f.P[(i + 1) % 4]), white, 1, lw, roundCaps: true);

        // Eyes: two bold upright bars on the face turned most toward the viewer.
        var eye = faces.OrderByDescending(f => Vector3.Transform(f.N, q).Z).First();
        var ec = eye.P.Aggregate(Vector3.Zero, (s, v) => s + v) / 4;
        Vector3 e1 = eye.P[1] - eye.P[0], e2 = eye.P[3] - eye.P[0];
        var vert = MathF.Abs(e1.Y) > MathF.Abs(e2.Y) ? e1 : e2;
        var horiz = vert == e1 ? e2 : e1;
        if (vert.Y < 0) vert = -vert;
        foreach (float side in new[] { -0.2f, 0.2f })
        {
            var mc = ec + horiz * side + vert * 0.02f;
            Vector3 a = S(mc - vert * 0.15f), b = S(mc + vert * 0.15f);
            float ew = MathF.Max(1.5f, (S(vert) - S(Vector3.Zero)).Length() * 0.12f);
            r.Line(a, b, dark, 0.7f, ew + 1.5f, roundCaps: true);
            r.Line(a, b, white, 1, ew, roundCaps: true);
        }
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
