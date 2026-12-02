using System.Runtime.InteropServices;

namespace DeskShardling;

/// <summary>Physical memory in use, from GlobalMemoryStatusEx.</summary>
internal static class MemoryLoad
{
    /// <summary>Fraction (0..1) of physical memory in use, or null if the query fails.</summary>
    public static float? Read()
    {
        var s = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref s) || s.TotalPhys == 0) return null;
        return 1 - (float)((double)s.AvailPhys / s.TotalPhys);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
}
