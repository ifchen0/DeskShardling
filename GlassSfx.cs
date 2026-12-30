using System.Numerics;
using System.Runtime.InteropServices;

namespace DeskShardling;

/// <summary>
/// Glass knocks (a bounce off the screen edge), the shape breaking and a husk's lighter break, synthesized
/// in memory and played without waiting. Each sound gets its own waveOut stream, which Windows mixes, so
/// one never cuts another off (PlaySound would: it plays one sound at a time). A stream is opened for the
/// sound and closed right after it ends, so nothing stays open between sounds.
/// </summary>
internal static class GlassSfx
{
    private const int Rate = 22050;
    /// <summary>The Sounds setting: off, nothing plays and the speakers are never kept awake.</summary>
    public static volatile bool Enabled;

    private const int MaxVoices = 8;                   // a burst of bounces past this just drops the extras

    /// <summary>
    /// Left and right edge of all monitors together (scene DIPs): a sound is panned by where across them it
    /// happens, so with monitors side by side one on the left is heard on the left. Windows can't tell where
    /// the speakers stand, so this assumes one pair in front of the lot.
    /// </summary>
    public static volatile float SpanLeft, SpanRight;
    private const double MaxPan = 0.75;                 // never all in one ear: hard panning is jarring on headphones
    private const double MaxLag = 0.00065;              // s: how much later the far ear hears a sound all to one side

    /// <summary>
    /// Pan for a sound at <paramref name="x"/>: left and right gains (equal power, 1 each in the middle) and
    /// how many samples the far ear lags (positive: the left one, for a sound on the right). Loudness alone sounds as if inside the
    /// head on headphones; a real sound off to one side also reaches the far ear a little later.
    /// </summary>
    private static (double l, double r, int lag) Pan(float x)
    {
        float w = SpanRight - SpanLeft;
        double p = w > 0 ? Math.Clamp((x - SpanLeft) / w * 2 - 1, -1, 1) * MaxPan : 0;
        double a = (p + 1) * Math.PI / 4;
        return (Math.Sqrt(2) * Math.Cos(a), Math.Sqrt(2) * Math.Sin(a), (int)Math.Round(p * MaxLag * Rate));
    }

    /// <summary>
    /// A bounce at <paramref name="speed"/> DIP/s. Made fresh each time (well under a millisecond): harder
    /// knocks are louder and ring a little lower and longer, soft ones just quiet (volume rises faster than
    /// speed at first, so a gentle touch is still heard), and each is detuned a little, so a run of bounces
    /// doesn't repeat one sound. Only a near-standstill nudge is skipped: it would be inaudible anyway.
    /// </summary>
    public static void Knock(float speed, float x)
    {
        if (!Enabled || speed < 40) return;
        double u = Math.Clamp(speed / 3000.0, 0, 1);
        var rng = new Random(HashCode.Combine((int)speed, Environment.TickCount64));
        Play(MakeKnock(rng, volume: 0.18 * Math.Pow(u, 0.6), pitch: 1.08 - 0.14 * u + (rng.NextDouble() - 0.5) * 0.06,
                       length: 0.1 + 0.08 * u), x);
    }

    /// <summary>
    /// A click sending it off as a die: one short tap, like a bounce's, as it leaves. The farther it is
    /// thrown (<paramref name="distance"/> DIPs, 0 rolled where it stands, up to about 600) the louder, and
    /// a touch lower and longer. Detuned a little each time, so clicking again and again doesn't repeat one sound.
    /// </summary>
    public static void Clack(float distance, float x)
    {
        if (!Enabled) return;
        double u = Math.Clamp(distance / 600.0, 0, 1);
        var rng = new Random(HashCode.Combine((int)distance, Environment.TickCount64));
        Play(MakeKnock(rng, volume: 0.031 + 0.059 * u, pitch: 1.06 - 0.12 * u + (rng.NextDouble() - 0.5) * 0.06,
                       length: 0.08 + 0.04 * u), x);
    }

    /// <summary>
    /// A bubble popping out: one soft tap, as a gentle bounce sounds, quiet enough to pass as the shape
    /// muttering to itself. Detuned a little each time.
    /// </summary>
    public static void Mutter(float x)
    {
        if (!Enabled) return;
        var rng = new Random(Environment.TickCount);
        Play(MakeKnock(rng, volume: 0.035, pitch: 1.0 + (rng.NextDouble() - 0.5) * 0.08, length: 0.09), x);
    }

    // Breaks are made fresh each time (a few milliseconds of work, only on a break), every one a little
    // different: how hard it was hit sets pitch and loudness (and for the shape, one piece heard landing or
    // two); the detuning and the pieces' timing are seeded from where, which way and when, so even the same
    // click twice differs.

    /// <summary>The shape breaking at <paramref name="at"/>; <paramref name="force"/> is its burst power plus the push (140 a fall, 500 a hit, 700 up a click).</summary>
    public static void Shatter(float force, Vector2 at, Vector2 push)
    {
        if (!Enabled) return;
        double u = Math.Clamp((force - 140) / 1000.0, 0, 1);
        var rng = new Random(Seed(at, push));
        Play(MakeBreak(rng, pitch: 1.1 - 0.18 * u + (rng.NextDouble() - 0.5) * 0.08, volume: 0.1 + 0.08 * u,
                       tinkles: u < 0.5 ? 1 : 2, length: 0.45 + 0.1 * u), at.X);
    }

    /// <summary>
    /// A husk breaking at <paramref name="at"/>, hit at <paramref name="speed"/> DIP/s (0: it just went): the
    /// crack alone, no pieces after it, since husks often go several at once.
    /// </summary>
    public static void HuskBreak(float speed, Vector2 at, Vector2 push)
    {
        if (!Enabled) return;
        double u = Math.Clamp(speed / 2000.0, 0, 1);
        var rng = new Random(Seed(at, push));
        Play(MakeBreak(rng, pitch: 1.36 - 0.14 * u + (rng.NextDouble() - 0.5) * 0.1, volume: 0.06 + 0.05 * u,
                       tinkles: 0, length: 0.25), at.X);
    }

    /// <summary>A red husk going off: a single short glass crack, a little lower than a husk's break, no pieces after it.</summary>
    public static void Pop(float x)
    {
        if (!Enabled) return;
        var rng = new Random(HashCode.Combine((int)x, Environment.TickCount64));
        Play(MakeBreak(rng, pitch: 1.0 + (rng.NextDouble() - 0.5) * 0.08, volume: 0.11,
                       tinkles: 0, length: 0.14), x);
    }

    private static int Seed(Vector2 at, Vector2 push) =>
        HashCode.Combine((int)at.X, (int)at.Y, (int)push.X, (int)push.Y, Environment.TickCount64 / 100);

    private static int _voices;

    /// <summary>
    /// Play on a stream of its own, opened off the UI thread: opening takes about 50 ms, and 300-400 ms when
    /// no other sound has played for a while (the speakers wake up), which would stall the frame. The sound
    /// is late by as much; with other audio playing it is not. The samples and header are copied to
    /// unmanaged memory (the device reads them while playing); a timer a little past the sound's end stops,
    /// closes and frees it all. Mono <paramref name="mono"/> goes out as stereo, panned to <paramref name="x"/>.
    /// </summary>
    private static void Play(short[] mono, float x)
    {
        if (Interlocked.Increment(ref _voices) > MaxVoices) { Interlocked.Decrement(ref _voices); return; }
        var (l, r, lag) = Pan(x);
        Task.Run(() => Start(Stereo(mono, l, r, lag)));
    }

    /// <summary>
    /// Interleaved stereo from <paramref name="mono"/>: each side scaled by its gain, the far side starting
    /// |<paramref name="lag"/>| samples late (left when positive); the sound runs that much longer.
    /// </summary>
    private static short[] Stereo(short[] mono, double l, double r, int lag)
    {
        int dl = Math.Max(0, lag), dr = Math.Max(0, -lag), n = mono.Length + Math.Abs(lag);
        var pcm = new short[n * 2];
        for (int i = 0; i < mono.Length; i++)
        {
            pcm[2 * (i + dl)] = (short)Math.Clamp(Math.Round(mono[i] * l), short.MinValue, short.MaxValue);
            pcm[2 * (i + dr) + 1] = (short)Math.Clamp(Math.Round(mono[i] * r), short.MinValue, short.MaxValue);
        }
        return pcm;
    }

    /// <summary>Plays 16-bit stereo <paramref name="pcm"/> (left and right interleaved).</summary>
    private static void Start(short[] pcm)
    {
        IntPtr hwo = IntPtr.Zero, data = IntPtr.Zero, hdr = IntPtr.Zero;
        int hdrSize = Marshal.SizeOf<WaveHeader>();
        try
        {
            var fmt = new WaveFormat
            {
                Tag = 1, Channels = 2, SamplesPerSec = Rate, AvgBytesPerSec = Rate * 4, BlockAlign = 4, BitsPerSample = 16,
            };
            if (waveOutOpen(out hwo, WaveMapper, ref fmt, IntPtr.Zero, IntPtr.Zero, CallbackNull) != 0) { hwo = IntPtr.Zero; throw new IOException(); }
            data = Marshal.AllocHGlobal(pcm.Length * 2);
            Marshal.Copy(pcm, 0, data, pcm.Length);
            hdr = Marshal.AllocHGlobal(hdrSize);
            Marshal.StructureToPtr(new WaveHeader { Data = data, BufferLength = (uint)(pcm.Length * 2) }, hdr, false);
            if (waveOutPrepareHeader(hwo, hdr, hdrSize) != 0 || waveOutWrite(hwo, hdr, hdrSize) != 0) throw new IOException();
        }
        catch (Exception e) when (e is IOException or DllNotFoundException or EntryPointNotFoundException)
        {
            Close(hwo, hdr, data, hdrSize);
            return;
        }
        var (h, d, b) = (hwo, data, hdr);
        Task.Delay(pcm.Length / 2 * 1000 / Rate + 150).ContinueWith(_ => Close(h, b, d, hdrSize));
    }

    // ---------------------------------------------------------------- keeping the speakers awake

    private const int WarmHold = 3_000;                 // ms the speakers stay awake after the last call
    private static long _warmUntil;                     // Environment.TickCount64
    private static int _warm;                           // 1 while the silent stream is opening or playing
    private static IntPtr _warmHwo, _warmHdr, _warmData;
    private static Timer? _coolTimer;

    /// <summary>
    /// A sound may be coming: keep the speakers awake for the next <see cref="WarmHold"/> ms, by playing
    /// silence on a stream of its own. Measured: after a quiet spell a stream takes 300-400 ms to open
    /// (the speakers wake up), about 25 ms while anything plays; merely holding a stream open doesn't keep
    /// them awake, playing does. Cheap to call every frame.
    /// </summary>
    public static void KeepWarm()
    {
        if (!Enabled) return;                           // turned off: a warm stream still open closes on its timer
        Volatile.Write(ref _warmUntil, Environment.TickCount64 + WarmHold);
        if (Interlocked.CompareExchange(ref _warm, 1, 0) != 0) return;
        Task.Run(OpenWarm);
    }

    private static void OpenWarm()
    {
        int hdrSize = Marshal.SizeOf<WaveHeader>();
        try
        {
            var fmt = new WaveFormat
            {
                Tag = 1, Channels = 1, SamplesPerSec = Rate, AvgBytesPerSec = Rate * 2, BlockAlign = 2, BitsPerSample = 16,
            };
            if (waveOutOpen(out _warmHwo, WaveMapper, ref fmt, IntPtr.Zero, IntPtr.Zero, CallbackNull) != 0) { _warmHwo = IntPtr.Zero; throw new IOException(); }
            int bytes = Rate;                           // half a second of silence, looped
            _warmData = Marshal.AllocHGlobal(bytes);
            Marshal.Copy(new byte[bytes], 0, _warmData, bytes);
            _warmHdr = Marshal.AllocHGlobal(hdrSize);
            Marshal.StructureToPtr(new WaveHeader
            {
                Data = _warmData, BufferLength = (uint)bytes, Flags = WhdrBeginLoop | WhdrEndLoop, Loops = int.MaxValue,
            }, _warmHdr, false);
            if (waveOutPrepareHeader(_warmHwo, _warmHdr, hdrSize) != 0 || waveOutWrite(_warmHwo, _warmHdr, hdrSize) != 0) throw new IOException();
        }
        catch (Exception e) when (e is IOException or DllNotFoundException or EntryPointNotFoundException)
        {
            CloseWarm();
            return;
        }
        _coolTimer = new Timer(_ =>
        {
            if (Environment.TickCount64 < Volatile.Read(ref _warmUntil)) return;
            _coolTimer?.Dispose();
            _coolTimer = null;
            CloseWarm();
        }, null, 1000, 1000);
    }

    private static void CloseWarm()
    {
        if (_warmHwo != IntPtr.Zero)
        {
            waveOutReset(_warmHwo);
            if (_warmHdr != IntPtr.Zero) waveOutUnprepareHeader(_warmHwo, _warmHdr, Marshal.SizeOf<WaveHeader>());
            waveOutClose(_warmHwo);
        }
        if (_warmHdr != IntPtr.Zero) Marshal.FreeHGlobal(_warmHdr);
        if (_warmData != IntPtr.Zero) Marshal.FreeHGlobal(_warmData);
        _warmHwo = _warmHdr = _warmData = IntPtr.Zero;
        Volatile.Write(ref _warm, 0);                   // a later call opens it again
    }

    private static void Close(IntPtr hwo, IntPtr hdr, IntPtr data, int hdrSize)
    {
        if (hwo != IntPtr.Zero)
        {
            waveOutReset(hwo);                          // anything still queued is marked done
            if (hdr != IntPtr.Zero) waveOutUnprepareHeader(hwo, hdr, hdrSize);
            waveOutClose(hwo);
        }
        if (hdr != IntPtr.Zero) Marshal.FreeHGlobal(hdr);
        if (data != IntPtr.Zero) Marshal.FreeHGlobal(data);
        Interlocked.Decrement(ref _voices);
    }

    /// <summary>A short glass tap: a click of noise over a few fast-dying inharmonic partials.</summary>
    private static short[] MakeKnock(Random rng, double volume, double pitch, double length)
    {
        (double f, double a, double d)[] partials = { (1180, 1.0, 30), (2950, 0.5, 45), (5400, 0.25, 70) };
        for (int k = 1; k < partials.Length; k++)       // the upper partials shift a little against the lowest
            partials[k].f *= 1 + (rng.NextDouble() - 0.5) * 0.04;
        int n = (int)(Rate * length);
        var s = new double[n];
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate;
            double v = 0;
            foreach (var (f, a, d) in partials) v += a * Math.Exp(-d * t) * Math.Sin(2 * Math.PI * f * pitch * t);
            v /= 1.75;
            v += (rng.NextDouble() * 2 - 1) * 0.6 * Math.Exp(-t / 0.004);   // the contact click
            s[i] = v;
        }
        return Pcm(s, volume, 0.001);
    }

    /// <summary>
    /// A break in two layers: the crack, a cluster of inharmonic glass partials struck at once (a breath of
    /// high noise only for the first 2 ms, so it doesn't hiss), then a few pieces landing, each a short
    /// two-partial ping, sparser and quieter as they go.
    /// </summary>
    private static short[] MakeBreak(Random rng, double pitch, double volume, int tinkles, double length)
    {
        int n = (int)(Rate * length);
        var s = new double[n];

        (double f, double a, double d)[] crack =
        {
            (1870, 0.8, 22), (2740, 1.0, 26), (3960, 0.7, 34), (5230, 0.5, 45), (6810, 0.3, 60),
        };
        for (int k = 0; k < crack.Length; k++)                // detune per version: no two alike
            crack[k].f *= pitch * (1 + (rng.NextDouble() - 0.5) * 0.06);
        double prev = 0;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate;
            double v = 0;
            foreach (var (f, a, d) in crack) v += a * Math.Exp(-d * t) * Math.Sin(2 * Math.PI * f * t);
            double noise = rng.NextDouble() * 2 - 1;
            v += (noise - prev) * 0.5 * Math.Exp(-t / 0.002);  // differenced: high-passed, a tick not a hiss
            prev = noise;
            s[i] = v / 3.3;
        }

        double at = 0.05;
        for (int k = 0; k < tinkles; k++)
        {
            at += 0.04 + rng.NextDouble() * 0.07;
            double f1 = (3200 + rng.NextDouble() * 2600) * pitch, f2 = f1 * (2.6 + rng.NextDouble() * 0.3);
            double amp = 0.45 * Math.Pow(0.7, k);
            int i0 = (int)(at * Rate);
            for (int i = i0; i < n; i++)
            {
                double t = (i - i0) / (double)Rate;
                double env = Math.Exp(-t * 40);
                if (env < 0.002) break;
                s[i] += amp * env * Math.Min(1, t / 0.001) * (Math.Sin(2 * Math.PI * f1 * t) + 0.4 * Math.Sin(2 * Math.PI * f2 * t));
            }
        }
        return Pcm(s, volume, 0.001);
    }

    /// <summary>16-bit mono PCM from samples around ±1, peak-normalized to <paramref name="volume"/>.</summary>
    private static short[] Pcm(double[] s, double volume, double attack)
    {
        int n = s.Length;
        double peak = s.Max(Math.Abs);
        if (peak <= 0) peak = 1;
        var pcm = new short[n];
        double length = n / (double)Rate;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate;
            double env = Math.Min(1, t / attack) * Math.Min(1, (length - t) / 0.02);  // no clicks at either end
            pcm[i] = (short)Math.Round(s[i] / peak * env * volume * short.MaxValue);
        }
        return pcm;
    }

    // ---------------------------------------------------------------- waveOut

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint SamplesPerSec, AvgBytesPerSec;
        public ushort BlockAlign, BitsPerSample, Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public IntPtr Data;
        public uint BufferLength, BytesRecorded;
        public IntPtr User;
        public uint Flags, Loops;
        public IntPtr Next, Reserved;
    }

    private const uint WaveMapper = 0xFFFFFFFF, CallbackNull = 0, WhdrBeginLoop = 0x4, WhdrEndLoop = 0x8;

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr hwo, uint device, ref WaveFormat fmt, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr hdr, int size);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr hwo, IntPtr hdr, int size);
    [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr hwo);    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr hdr, int size);
    [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr hwo);
}
