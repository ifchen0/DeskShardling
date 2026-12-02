using System;
using System.Runtime.InteropServices;

namespace DeskShardling;

/// <summary>
/// How hard the CPU is working, averaged over the last few samples. Call <see cref="Sample"/> about once a second.
/// Each sample is the larger of the whole-machine load and the busiest core's load (weighted down):
/// a game or build that saturates one or two cores barely moves the average on a many-core machine,
/// yet the machine is clearly busy.
/// </summary>
internal sealed class CpuLoad
{
    private const float CoreWeight = 0.75f;             // one core fully busy counts as 75% load

    private readonly float[] _window;
    private int _count, _next;
    private Times[] _prev = Array.Empty<Times>();
    private long _idle, _kernel, _user;                 // fallback: whole-machine totals
    private bool _primed;

    public CpuLoad(int samples = 5) => _window = new float[samples];

    /// <summary>Average load (0..1) over the window, or null before the first full interval.</summary>
    public float? Average { get; private set; }

    public void Sample()
    {
        float? load = PerCore() ?? WholeMachine();
        if (load is not { } l) return;
        _window[_next] = l;
        _next = (_next + 1) % _window.Length;
        _count = Math.Min(_count + 1, _window.Length);
        float sum = 0;
        for (int i = 0; i < _count; i++) sum += _window[i];
        Average = sum / _count;
    }

    /// <summary>max(machine load, busiest core x weight) since the last call, or null if unavailable / first call.</summary>
    private float? PerCore()
    {
        int n = Environment.ProcessorCount;
        var now = new Times[n];
        int size = Marshal.SizeOf<Times>() * n;
        if (NtQuerySystemInformation(SystemProcessorPerformanceInformation, now, size, out int got) != 0 || got < Marshal.SizeOf<Times>())
            return null;
        n = got / Marshal.SizeOf<Times>();              // only the processors it filled in (current group)

        var prev = _prev;
        _prev = now;
        if (prev.Length != now.Length) return null;     // first call: nothing to compare yet

        long idleAll = 0, totalAll = 0;
        float busiest = 0;
        for (int i = 0; i < n; i++)
        {
            long idle = now[i].Idle - prev[i].Idle;
            long total = (now[i].Kernel - prev[i].Kernel) + (now[i].User - prev[i].User); // kernel includes idle
            if (total <= 0) continue;
            idleAll += idle;
            totalAll += total;
            busiest = MathF.Max(busiest, 1 - (float)idle / total);
        }
        if (totalAll <= 0) return null;
        float machine = 1 - (float)idleAll / totalAll;
        return Math.Clamp(MathF.Max(machine, busiest * CoreWeight), 0, 1);
    }

    /// <summary>Whole-machine load from GetSystemTimes, if per-core figures aren't available.</summary>
    private float? WholeMachine()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user)) return null;
        float? load = null;
        if (_primed)
        {
            long total = (kernel - _kernel) + (user - _user); // kernel time includes idle time
            if (total > 0) load = Math.Clamp(1 - (float)(idle - _idle) / total, 0, 1);
        }
        _idle = idle; _kernel = kernel; _user = user;
        _primed = true;
        return load;
    }

    private const int SystemProcessorPerformanceInformation = 8;

    [StructLayout(LayoutKind.Sequential)]
    private struct Times
    {
        public long Idle, Kernel, User, Dpc, Interrupt;
        public uint InterruptCount;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, [Out] Times[] info, int length, out int returned);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}
