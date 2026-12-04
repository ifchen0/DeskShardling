using System.Runtime.InteropServices;

namespace DeskShardling;

/// <summary>
/// How hard the machine is paging: pages read back from disk to resolve hard faults
/// ("\Memory\Pages Input/sec"), averaged over the last few samples so short bursts don't count.
/// A single-instance counter, so a read costs well under a millisecond. Call <see cref="Sample"/>
/// about once a second; if the counter is unavailable it gives up for good.
/// </summary>
internal sealed class PagingLoad : IDisposable
{
    private IntPtr _query, _counter;
    private bool _failed, _primed;
    private readonly float[] _window;
    private int _count, _next;

    public PagingLoad(int samples = 5) => _window = new float[samples];

    /// <summary>Average pages read in per second over the window, or null before the first reading.</summary>
    public float? Average { get; private set; }

    public void Sample()
    {
        if (_failed) return;
        if (_query == IntPtr.Zero &&
            (PdhOpenQuery(null, IntPtr.Zero, out _query) != 0 ||
             PdhAddEnglishCounter(_query, @"\Memory\Pages Input/sec", IntPtr.Zero, out _counter) != 0))
        {
            _failed = true;
            return;
        }
        if (PdhCollectQueryData(_query) != 0) return;
        if (!_primed) { _primed = true; return; }   // rates need two collections
        if (PdhGetFormattedCounterValue(_counter, PDH_FMT_DOUBLE, IntPtr.Zero, out var v) != 0 || v.Status > 1) return;

        _window[_next] = (float)Math.Max(0, v.Value);
        _next = (_next + 1) % _window.Length;
        _count = Math.Min(_count + 1, _window.Length);
        float sum = 0;
        for (int i = 0; i < _count; i++) sum += _window[i];
        Average = sum / _count;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }

    private const uint PDH_FMT_DOUBLE = 0x200;

    // PDH_FMT_COUNTERVALUE with a double value.
    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue
    {
        public uint Status;
        public double Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out CounterValue value);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);
}
