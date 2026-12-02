using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;

namespace DeskShardling;

/// <summary>Monitor work areas in physical screen pixels, primary monitor first.</summary>
internal static class Monitors
{
    public static List<Int32Rect> WorkAreas()
    {
        var list = new List<Int32Rect>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr dc, ref RECT r, IntPtr d) =>
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(h, ref mi))
            {
                var w = mi.rcWork;
                var rect = new Int32Rect(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top);
                if ((mi.dwFlags & MONITORINFOF_PRIMARY) != 0) list.Insert(0, rect);
                else list.Add(rect);
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private const int MONITORINFOF_PRIMARY = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, ref RECT rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
}
