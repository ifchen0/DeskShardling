using System.Runtime.InteropServices;

namespace DeskShardling;

/// <summary>
/// GPU utilisation the way Task Manager shows it: each engine's use summed over all processes,
/// then the busiest engine. Read through the "GPU Engine" performance counters, which list every
/// process on every engine (hundreds of instances, a few milliseconds per read), so callers should
/// sample rarely. The query is opened on first use and kept; if the counters are unavailable it
/// gives up for good.
/// </summary>
internal sealed class GpuLoad : IDisposable
{
    private IntPtr _query, _counter;
    private bool _failed, _primed;

    /// <summary>Busiest engine's utilisation (0..1) since the previous call, or null (first call / unavailable).</summary>
    public float? Sample()
    {
        if (_failed) return null;
        if (_query == IntPtr.Zero)
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out _query) != 0 ||
                PdhAddEnglishCounter(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _counter) != 0)
            {
                _failed = true;
                return null;
            }
        }
        if (PdhCollectQueryData(_query) != 0) return null;
        if (!_primed) { _primed = true; return null; }  // rates need two collections

        uint size = 0;
        PdhGetFormattedCounterArray(_counter, PDH_FMT_DOUBLE, ref size, out _, IntPtr.Zero);
        if (size == 0) return null;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(_counter, PDH_FMT_DOUBLE, ref size, out uint count, buf) != 0) return null;
            var perEngine = new Dictionary<string, double>();
            int stride = Marshal.SizeOf<Item>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<Item>(buf + i * stride);
                if (item.Status != 0) continue;
                // "pid_<n>_luid_<a>_<b>_phys_<p>_eng_<e>_engtype_<type>": the engine is everything from "_luid_".
                string name = Marshal.PtrToStringUni(item.Name) ?? "";
                int at = name.IndexOf("_luid_", StringComparison.Ordinal);
                string engine = at >= 0 ? name[at..] : name;
                perEngine[engine] = perEngine.GetValueOrDefault(engine) + item.Value;
            }
            return perEngine.Count == 0 ? 0 : (float)Math.Clamp(perEngine.Values.Max() / 100, 0, 1);
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }

    private const uint PDH_FMT_DOUBLE = 0x200;

    // PDH_FMT_COUNTERVALUE_ITEM_W with a double value.
    [StructLayout(LayoutKind.Sequential)]
    private struct Item
    {
        public IntPtr Name;
        public uint Status;
        public double Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);
}
