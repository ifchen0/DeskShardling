using System.Runtime.InteropServices;
using SharpGen.Runtime;
using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// Out of the way of a full-screen game or video: while the app in front fills the monitor the cube is on
/// (and Windows says so too), the whole window is hidden and nothing is drawn or sampled. Do Not Disturb
/// alone doesn't hide it. It vanishes at once and fades back in. A summon (shake, relaunch) brings it back until that full-screen spell ends.
/// </summary>
internal sealed partial class ToyWindow
{
    private bool _fsHidden;                             // hidden for a full-screen app
    private bool _fsKeep;                               // summoned while hidden: stay shown until full-screen ends

    /// <summary>Called with each full-screen / Do Not Disturb check.</summary>
    private void UpdateFullScreenHide(int quns)
    {
        bool full = (quns is QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN) && ForegroundFillsToyMonitor();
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

    /// <summary>The foreground window covers the whole monitor the cube is on.</summary>
    private bool ForegroundFillsToyMonitor()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _hwnd || !GetWindowRect(fg, out var r)) return false;
        var mon = MonitorFromWindow(fg, MONITOR_DEFAULTTONULL);
        if (mon == IntPtr.Zero) return false;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return false;
        var m = mi.rcMonitor;
        if (r.Left > m.Left || r.Top > m.Top || r.Right < m.Right || r.Bottom < m.Bottom) return false;
        var at = ToPx(_scene.P.X, _scene.P.Y);
        return MonitorFromPoint(new POINT { X = (int)at.X, Y = (int)at.Y }, MONITOR_DEFAULTTONEAREST) == mon;
    }

    private const int QUNS_BUSY = 2, QUNS_RUNNING_D3D_FULL_SCREEN = 3;
    private const int SW_HIDE = 0;
    private const uint MONITOR_DEFAULTTONULL = 0, MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO info);
}
