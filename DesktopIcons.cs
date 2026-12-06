using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DeskShardling;

/// <summary>
/// Screen rectangles (physical pixels) of the desktop icons, icon and label together, read from
/// the shell's icon list view. The list lives in Explorer, so each item's rect is fetched through
/// a small buffer allocated in Explorer's memory. Empty when the icons are hidden or can't be read.
/// </summary>
internal static class DesktopIcons
{
    public static List<Int32Rect> Collect()
    {
        var list = new List<Int32Rect>();
        IntPtr lv = FindListView();
        if (lv == IntPtr.Zero || !IsWindowVisible(lv)) return list;
        if (!Send(lv, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero, out IntPtr count) || count <= 0) return list;

        GetWindowThreadProcessId(lv, out uint pid);
        IntPtr proc = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, pid);
        if (proc == IntPtr.Zero) return list;
        IntPtr mem = VirtualAllocEx(proc, IntPtr.Zero, 16, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        try
        {
            if (mem == IntPtr.Zero) return list;
            var origin = new POINT();
            ClientToScreen(lv, ref origin);
            var r = new int[4];
            for (int i = 0; i < (int)count; i++)
            {
                Array.Clear(r);                         // r[0] = LVIR_BOUNDS: icon plus label
                if (!WriteProcessMemory(proc, mem, r, 16, out _) ||
                    !Send(lv, LVM_GETITEMRECT, i, mem, out IntPtr ok) || ok == IntPtr.Zero ||
                    !ReadProcessMemory(proc, mem, r, 16, out _))
                    continue;
                int w = r[2] - r[0], h = r[3] - r[1];
                if (w > 0 && h > 0) list.Add(new Int32Rect(r[0] + origin.X, r[1] + origin.Y, w, h));
            }
        }
        finally
        {
            if (mem != IntPtr.Zero) VirtualFreeEx(proc, mem, 0, MEM_RELEASE);
            CloseHandle(proc);
        }
        return list;
    }

    // Progman > SHELLDLL_DefView > SysListView32; the view moves under a WorkerW while a
    // wallpaper slideshow or live wallpaper is active.
    private static IntPtr FindListView()
    {
        IntPtr view = FindWindowEx(FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
        for (IntPtr w = IntPtr.Zero; view == IntPtr.Zero;)
        {
            w = FindWindowEx(IntPtr.Zero, w, "WorkerW", null);
            if (w == IntPtr.Zero) return IntPtr.Zero;
            view = FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
        }
        return FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
    }

    // Time-limited: a hung Explorer must not stall the toy's thread.
    private static bool Send(IntPtr hwnd, int msg, IntPtr w, IntPtr l, out IntPtr result) =>
        SendMessageTimeout(hwnd, msg, w, l, SMTO_ABORTIFHUNG, 100, out result) != IntPtr.Zero;

    private const int LVM_GETITEMCOUNT = 0x1004, LVM_GETITEMRECT = 0x100E;
    private const int SMTO_ABORTIFHUNG = 0x2;
    private const int PROCESS_VM_OPERATION = 0x8, PROCESS_VM_READ = 0x10, PROCESS_VM_WRITE = 0x20;
    private const int MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref POINT p);
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr w, IntPtr l, int flags, int timeout, out IntPtr result);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern IntPtr VirtualAllocEx(IntPtr proc, IntPtr addr, nint size, int type, int protect);
    [DllImport("kernel32.dll")] private static extern bool VirtualFreeEx(IntPtr proc, IntPtr addr, nint size, int type);
    [DllImport("kernel32.dll")] private static extern bool WriteProcessMemory(IntPtr proc, IntPtr addr, int[] buf, nint size, out nint done);
    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, int[] buf, nint size, out nint done);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
