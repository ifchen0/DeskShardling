using System.IO;
using System.Runtime.InteropServices;

namespace DeskShardling;

/// <summary>
/// A soft glass "ting", made once in memory as a WAV and played without waiting. A few struck partials
/// (the higher ones fading faster) after a short attack: a glass, not a beep, quiet enough not to startle.
/// </summary>
internal static class Chime
{
    private const int Rate = 22050;
    private const double Length = 0.9;                  // seconds
    private const double Volume = 0.22;                 // of full scale

    // Pinned for good: PlaySound reads the buffer while it plays, after the call has returned.
    private static readonly Lazy<GCHandle> Wav = new(() => GCHandle.Alloc(Make(), GCHandleType.Pinned));

    public static void Play()
    {
        try { PlaySound(Wav.Value.AddrOfPinnedObject(), IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    private static byte[] Make()
    {
        // Frequency, level and decay rate (1/s) of each partial: inharmonic ratios ring like glass.
        (double f, double a, double d)[] partials = { (1568, 1.0, 5), (4170, 0.35, 9), (7350, 0.12, 16) };
        int n = (int)(Rate * Length);
        using var ms = new MemoryStream(44 + n * 2);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(n * 2);
        double norm = partials.Sum(p => p.a);
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate;
            double s = 0;
            foreach (var (f, a, d) in partials) s += a * Math.Exp(-d * t) * Math.Sin(2 * Math.PI * f * t);
            double attack = Math.Min(1, t / 0.004);     // 4 ms in, no click
            double tail = Math.Min(1, (Length - t) / 0.05);  // and out
            w.Write((short)Math.Round(s / norm * attack * tail * Volume * short.MaxValue));
        }
        return ms.ToArray();
    }

    private const uint SND_ASYNC = 0x0001, SND_NODEFAULT = 0x0002, SND_MEMORY = 0x0004;

    [DllImport("winmm.dll")]
    private static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);
}
