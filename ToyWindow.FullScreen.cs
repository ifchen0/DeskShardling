using System.Runtime.InteropServices;
using System.Text;
using SharpGen.Runtime;
using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// Out of the way of a full-screen game or video: while one is on top on the monitor the cube is on,
/// focused or not (and Windows says so too), the whole window is hidden and nothing is drawn or sampled. Presentation
/// mode alone doesn't hide it. It vanishes at once and fades back in. A summon (shake, relaunch) brings it back until that full-screen spell ends.
/// </summary>
internal sealed partial class ToyWindow
{
    private bool _fsHidden;                             // hidden for a full-screen app
    private IntPtr _fsApp;                              // the full-screen window it is hidden for
    private bool _fsKeep;                               // summoned while hidden: stay shown until full-screen ends

    /// <summary>Called with each full-screen / presentation check.</summary>
    private void UpdateFullScreenHide(int quns)
    {
        _fsApp = quns is QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN ? FullScreenAppOn(ToyMonitor(), _hwnd) : IntPtr.Zero;
        bool full = _fsApp != IntPtr.Zero;
        if (!full) _fsKeep = false;
        // Not in the middle of the user's own doing, nor while leaving.
        bool hide = full && !_fsKeep && !_pressed && !_slinging && _exitAt < 0;
        if (hide == _fsHidden) return;
        _fsHidden = hide;
        if (hide)
        {
            _pendingPoke = null;
            ShowWindow(_hwnd, SW_HIDE);
        }
        else Reveal();
    }

    /// <summary>A summon while hidden: show it now and keep it shown for the rest of this full-screen spell.</summary>
    private void RevealForSummon()
    {
        if (!_fsHidden) return;
        _fsHidden = false;
        _fsKeep = true;
        Reveal();
    }

    /// <summary>
    /// Hidden, and the user is in the full-screen app itself: quick sweeps in a game (panning an RTS) look
    /// like a shake. Working in another window beside it, a shake is meant.
    /// </summary>
    private bool ShakeIsGame => _fsHidden && GetForegroundWindow() == _fsApp;

    private const double RevealFade = 0.3;              // seconds to fade back in; hiding is instant (a game is just starting)
    private double _fadeFrom = double.NaN;              // clock time the fade-in began, NaN when not fading

    private void Reveal()
    {
        _fadeFrom = _clock.Elapsed.TotalSeconds;
        try { _gfx?.SetWholeOpacity(0); } catch (SharpGenException) { }   // before showing, so no full-opacity flash
        ShowWindow(_hwnd, SW_SHOWNA);
        KeepOnTop();
        _dirty = _wasActive = true;
    }

    /// <summary>Step the fade-in after a reveal. True while it is still under way.</summary>
    private bool FadeIn(double t)
    {
        if (double.IsNaN(_fadeFrom)) return false;
        double k = (t - _fadeFrom) / RevealFade;
        try
        {
            if (k >= 1) { _gfx?.SetWholeOpacity(null); _fadeFrom = double.NaN; return false; }
            _gfx?.SetWholeOpacity((float)k);
        }
        catch (SharpGenException) { _fadeFrom = double.NaN; return false; }
        return true;
    }

    private IntPtr ToyMonitor()
    {
        var at = ToPx(_scene.P.X, _scene.P.Y);
        return MonitorFromPoint(new POINT { X = (int)at.X, Y = (int)at.Y }, MONITOR_DEFAULTTONEAREST);
    }

    /// <summary>
    /// The full-screen window on top on this monitor, zero if an ordinary window or the desktop is.
    /// Windows' own full-screen state is for all monitors together, and the focus may be on another one,
    /// so this goes by the z-order.
    /// </summary>
    private static IntPtr FullScreenAppOn(IntPtr mon, IntPtr self)
    {
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return IntPtr.Zero;
        var m = mi.rcMonitor;
        var fg = GetForegroundWindow();
        var found = IntPtr.Zero;
        var cls = new StringBuilder(64);

        EnumWindows((h, _) =>                           // topmost first
        {
            if (h == self || !IsWindowVisible(h) || IsIconic(h) || !GetWindowRect(h, out var r)) return true;
            bool fills = r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
            // By monitor, not by overlap: a maximised window's border reaches a few pixels into the next one.
            if (!fills && MonitorFromWindow(h, MONITOR_DEFAULTTONULL) != mon) return true;
            if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;

            // Overlays (the handwriting layer covers a whole monitor) and small always-on-top windows
            // don't count, unless the user is in one.
            long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
            if (h != fg && ((ex & (WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW)) != 0 ||
                            !fills && (ex & WS_EX_TOPMOST) != 0))
                return !IsDesktop(h);

            // With no taskbar on the monitor, a merely maximised window fills it too.
            long style = GetWindowLongPtr(h, GWL_STYLE).ToInt64();
            bool maximised = (style & WS_MAXIMIZE) != 0 && (style & WS_CAPTION) == WS_CAPTION;
            if (fills && !maximised && !IsDesktop(h)) found = h;
            return false;
        }, IntPtr.Zero);
        return found;

        bool IsDesktop(IntPtr h)
        {
            cls.Clear();
            GetClassName(h, cls, cls.Capacity);
            return cls.ToString() is "Progman" or "WorkerW";
        }
    }

    private const int SW_HIDE = 0;
    private const int GWL_STYLE = -16, DWMWA_CLOAKED = 14;
    private const long WS_CAPTION = 0xC00000, WS_MAXIMIZE = 0x1000000;
    private const uint MONITOR_DEFAULTTONULL = 0, MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder name, int max);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
}
