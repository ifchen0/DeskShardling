using System;
using System.Runtime.InteropServices;

namespace DeskShardling;

/// <summary>
/// System-wide input activity: when the last input happened, and whether a mouse button is held.
/// Only timing is read, never which keys were pressed.
/// </summary>
internal static class UserInput
{
    /// <summary>Tick (ms, Environment.TickCount clock) of the last keyboard or mouse input, or null.</summary>
    public static uint? LastInputTick()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info) ? info.Time : null;
    }

    /// <summary>Seconds since <paramref name="tick"/>; wraps correctly across the 49-day tick rollover.</summary>
    public static double SecondsSince(uint tick) => unchecked((uint)Environment.TickCount - tick) / 1000.0;

    public static bool MouseButtonDown() =>
        GetAsyncKeyState(VK_LBUTTON) < 0 || GetAsyncKeyState(VK_RBUTTON) < 0 || GetAsyncKeyState(VK_MBUTTON) < 0;

    private const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_MBUTTON = 0x04;

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInputInfo info);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
