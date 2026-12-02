using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace DeskShardling;

/// <summary>
/// Collects the on-screen rectangles (physical pixels) of visible top-level windows,
/// i.e. the UI the toy should not sit on top of.
/// </summary>
internal static class WindowObstacles
{
    public static List<Int32Rect> Collect(IntPtr self) => CollectWithHandles(self).ConvertAll(w => w.Rect);

    /// <summary>Same windows as <see cref="Collect"/>, with their handles (to notice newly shown ones).</summary>
    public static List<(IntPtr Hwnd, Int32Rect Rect)> CollectWithHandles(IntPtr self)
    {
        var list = new List<(IntPtr, Int32Rect)>();
        var cls = new StringBuilder(64);

        EnumWindows((hwnd, _) =>
        {
            if (hwnd == self || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;

            // Hidden by the shell (other virtual desktops, suspended UWP frames, ...).
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            // Click-through overlays don't count as UI.
            if ((GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TRANSPARENT) != 0) return true;

            // The desktop itself (wallpaper / icon host) covers everything.
            cls.Clear();
            GetClassName(hwnd, cls, cls.Capacity);
            var name = cls.ToString();
            if (name is "Progman" or "WorkerW") return true;

            // Prefer the visible frame; GetWindowRect includes invisible resize borders.
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT r, Marshal.SizeOf<RECT>()) != 0 &&
                !GetWindowRect(hwnd, out r))
                return true;

            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w > 0 && h > 0) list.Add((hwnd, new Int32Rect(r.Left, r.Top, w, h)));
            return true;
        }, IntPtr.Zero);

        return list;
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_CLOAKED = 14;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
}
