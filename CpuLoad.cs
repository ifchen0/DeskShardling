using System;
using System.Runtime.InteropServices;

namespace DeskShardling;

/// <summary>
/// Whole-machine CPU load from GetSystemTimes, averaged over the last few samples.
/// Call <see cref="Sample"/> about once a second.
/// </summary>
internal sealed class CpuLoad
{
    private readonly float[] _window;
    private int _count, _next;
    private long _idle, _kernel, _user;
    private bool _primed;

    public CpuLoad(int samples = 5) => _window = new float[samples];

    /// <summary>Average load (0..1) over the window, or null before the first full interval.</summary>
    public float? Average { get; private set; }

    public void Sample()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user)) return;
        if (_primed)
        {
            long total = (kernel - _kernel) + (user - _user); // kernel time includes idle time
            if (total > 0)
            {
                float load = Math.Clamp(1 - (float)(idle - _idle) / total, 0, 1);
                _window[_next] = load;
                _next = (_next + 1) % _window.Length;
                _count = Math.Min(_count + 1, _window.Length);
                float sum = 0;
                for (int i = 0; i < _count; i++) sum += _window[i];
                Average = sum / _count;
            }
        }
        _idle = idle; _kernel = kernel; _user = user;
        _primed = true;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}
