using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Vector = System.Windows.Vector;

namespace DeskShardling;

/// <summary>
/// Transparent overlay covering every monitor (the virtual screen). Only the drawn shape catches the mouse;
/// fully transparent pixels pass clicks through to the desktop.
/// </summary>
public partial class MainWindow : Window
{
    private const double DragThreshold = 5;
    private const double RoamCheckInterval = 2;         // seconds between window-coverage checks
    private const double MaxShotGap = 5;                // max age (s) of the capture used for comparison

    private readonly ToyScene _scene = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Queue<(double t, Point p)> _trail = new();
    private double _lastT;
    private double _lastRoamCheck;
    private ScreenCapture? _prevShot;               // last capture, compared against to spot moving content
    private double _prevShotT = double.NegativeInfinity;
    private bool _wasActive = true;
    private const double SlowFrame = 1.0 / 30;          // repaint interval for in-place idle changes
    private bool _dirty;
    private double _lastPaint = double.NegativeInfinity;
    private readonly CpuLoad _cpu = new();
    private double _lastCpuSample = double.NegativeInfinity;

    private const double AwayDay = 300;                 // seconds without input before it dozes off
    private const double AwayNight = 60;                // ... between midnight and 6 am
    private uint _lastInputTick;
    private Vector2? _lastCursor;
    private bool _buttonWasDown;
    private HashSet<IntPtr>? _knownWindows;

    private bool _pressed;
    private Point _downPos;
    private Vector2 _grabOffset;

    public MainWindow()
    {
        InitializeComponent();

        CoverVirtualScreen();
        Canvas.Scene = _scene;

        SourceInitialized += (_, _) =>
        {
            MakeNoActivate();
            BuildField();
            ResetPosition();
        };
        CompositionTarget.Rendering += OnFrame;

        // Monitors added, removed or rearranged: re-cover them and keep the toy inside.
        EventHandler onDisplays = (_, _) => Dispatcher.BeginInvoke(() =>
        {
            CoverVirtualScreen();
            BuildField();
            if (_scene.Field != null) _scene.P = _scene.Field.Confine(_scene.P, ToyScene.Edge).p;
            _wasActive = true;
            ScheduleRepresent();
        });
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += onDisplays;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= onDisplays;

        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
    }

    /// <summary>
    /// After a monitor change the layered window can stay blank (its content is not presented
    /// again), and a still toy never repaints by itself. Hiding and re-showing the window forces
    /// a fresh present. Done twice, since display events come in bursts and the reset can land
    /// late; each new event restarts the countdown.
    /// </summary>
    private void ScheduleRepresent()
    {
        _representTimer?.Stop();
        int round = 0;
        _representTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _representTimer.Tick += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                ShowWindow(hwnd, SW_HIDE);
                ShowWindow(hwnd, SW_SHOWNA); // show without taking focus
            }
            Canvas.InvalidateVisual();
            if (++round == 1) _representTimer!.Interval = TimeSpan.FromSeconds(2);
            else _representTimer!.Stop();
        };
        _representTimer.Start();
    }

    private System.Windows.Threading.DispatcherTimer? _representTimer;
    private const int SW_HIDE = 0, SW_SHOWNA = 8;
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);

    private void CoverVirtualScreen()
    {
        // Inset by 1 DIP: a topmost window exactly covering a monitor counts as a full-screen app,
        // and Windows then switches on Do Not Disturb.
        Left = SystemParameters.VirtualScreenLeft + 1;
        Top = SystemParameters.VirtualScreenTop + 1;
        Width = SystemParameters.VirtualScreenWidth - 2;
        Height = SystemParameters.VirtualScreenHeight - 2;
    }

    // Monitor work areas in scene DIPs (relative to this window).
    private void BuildField()
    {
        if (PresentationSource.FromVisual(this) == null) return;
        var areas = new List<Rect>();
        foreach (var r in Monitors.WorkAreas())
            areas.Add(new Rect(PointFromScreen(new Point(r.X, r.Y)),
                               PointFromScreen(new Point(r.X + r.Width, r.Y + r.Height))));
        if (areas.Count > 0) _scene.Field = new Playfield(areas);
    }

    private void ResetPosition()
    {
        if (_scene.Field == null) return;
        var home = _scene.Field.Primary;
        _scene.P = new Vector2((float)(home.Left + home.Width / 2), (float)(home.Top + home.Height / 3));
        _scene.Intro(); // assemble from scattered shards at the new spot
        _wasActive = true;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        double t = _clock.Elapsed.TotalSeconds;
        double dt = Math.Min(t - _lastT, 1.0 / 30);
        _lastT = t;
        if (_scene.Field == null) return;
        if (_prevShot != null && t - _prevShotT > MaxShotGap) _prevShot = null; // don't hold a stale full-screen bitmap

        var cursor = ReadCursor();
        TrackInput(cursor);
        _scene.Cursor = cursor;
        if (_scene.ReadyToRoam && t - _lastRoamCheck > RoamCheckInterval)
        {
            _lastRoamCheck = t;
            _scene.PlanRoam(CollectObstacles(), MakeBusynessProbe(t));
        }
        _scene.Step(dt);

        if (t - _lastCpuSample >= 1)
        {
            _lastCpuSample = t;
            _cpu.Sample();
            if (_cpu.Average is { } load) _scene.SetCpuLoad(load);
            if (MemoryLoad.Read() is { } mem) _scene.SetMemoryLoad(mem);
            NoticeNewWindows();
        }

        // Every repaint of the full-screen layered window is costly: stop once everything is still,
        // and repaint in-place idle changes at a lower rate. Physics still steps every frame.
        bool active = _scene.IsActive;
        _dirty |= active || _wasActive;
        _wasActive = active;
        if (_dirty && (_scene.FullRate || t - _lastPaint >= SlowFrame))
        {
            Canvas.InvalidateVisual();
            _dirty = false;
            _lastPaint = t;
        }
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        _scene.Interrupt();
        _scene.Played();
        if (e.ClickCount == 2)
        {
            _pressed = false;
            var push = new Vector2((float)(_scene.P.X - p.X), (float)(_scene.P.Y - p.Y)) * 8;
            _scene.Shatter(push, 700);
            _wasActive = true;
            return;
        }

        _pressed = true;
        _downPos = p;
        _grabOffset = _scene.P - new Vector2((float)p.X, (float)p.Y);
        _trail.Clear();
        _trail.Enqueue((_clock.Elapsed.TotalSeconds, p));
        CaptureMouse();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!_pressed) return;
        var p = e.GetPosition(this);
        double t = _clock.Elapsed.TotalSeconds;

        if (!_scene.Dragging && (p - _downPos).Length > DragThreshold && _scene.State == ToyState.Intact)
        {
            _scene.Dragging = true;
            _scene.Vel = Vector2.Zero;
        }
        if (!_scene.Dragging) return;

        _scene.P = new Vector2((float)p.X, (float)p.Y) + _grabOffset;
        _trail.Enqueue((t, p));
        while (_trail.Count > 2 && t - _trail.Peek().t > 0.08) _trail.Dequeue();

        // Dragging rolls the shape in the direction of motion.
        var v = TrailVelocity(t, p);
        var target = new Vector3((float)v.Y, (float)-v.X, 0) * 0.006f;
        _scene.W = Vector3.Lerp(_scene.W, target, 0.3f);
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pressed) return;
        _pressed = false;
        ReleaseMouseCapture();
        var p = e.GetPosition(this);

        if (_scene.Dragging)
        {
            var v = TrailVelocity(_clock.Elapsed.TotalSeconds, p);
            _scene.Vel = Vector2.Clamp(new Vector2((float)v.X, (float)v.Y), new(-6000), new(6000));
            _scene.Dragging = false;
        }
        else
        {
            _scene.Poke(new Vector2((float)p.X, (float)p.Y));
        }
        _wasActive = true;
    }

    private Vector TrailVelocity(double now, Point p)
    {
        var (t0, p0) = _trail.Peek();
        double dt = now - t0;
        return dt > 0.005 ? (p - p0) / dt : new Vector();
    }

    private void Shatter_Click(object sender, RoutedEventArgs e)
    {
        _scene.Shatter(Vector2.Zero, 700);
        _wasActive = true;
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    // The window only gets mouse events over the drawn shape, so poll the global cursor.
    private Vector2? ReadCursor()
    {
        if (PresentationSource.FromVisual(this) == null || !GetCursorPos(out var pt)) return null;
        var p = PointFromScreen(new Point(pt.X, pt.Y));
        return new Vector2((float)p.X, (float)p.Y);
    }

    /// <summary>
    /// Away / typing detection from input timing only. Input with the cursor still and no mouse
    /// button held (this frame or the last) is taken as a keystroke.
    /// </summary>
    private void TrackInput(Vector2? cursor)
    {
        if (UserInput.LastInputTick() is not { } tick) return;
        bool button = UserInput.MouseButtonDown();
        if (_lastInputTick != 0 && tick != _lastInputTick && cursor == _lastCursor && !button && !_buttonWasDown)
            _scene.KeyPressed();
        _lastInputTick = tick;
        _lastCursor = cursor;
        _buttonWasDown = button;

        // Late at night it dozes off sooner.
        double away = DateTime.Now.Hour < 6 ? AwayNight : AwayDay;
        _scene.SetUserAway(UserInput.SecondsSince(tick) > away);
    }

    /// <summary>Glance at the largest window that appeared since the last check.</summary>
    private void NoticeNewWindows()
    {
        if (PresentationSource.FromVisual(this) == null) return;
        var windows = WindowObstacles.CollectWithHandles(new WindowInteropHelper(this).Handle);
        var known = _knownWindows;
        _knownWindows = windows.Select(w => w.Hwnd).ToHashSet();
        if (known == null) return; // first look: everything is "new"

        Rect? best = null;
        foreach (var (hwnd, r) in windows)
        {
            if (known.Contains(hwnd)) continue;
            var rect = new Rect(PointFromScreen(new Point(r.X, r.Y)),
                                PointFromScreen(new Point(r.X + r.Width, r.Y + r.Height)));
            // Skip menus, tooltips and other small popups, and anything off-screen.
            if (rect.Width < 150 || rect.Height < 100 || !rect.IntersectsWith(new Rect(0, 0, Width, Height))) continue;
            if (best == null || rect.Width * rect.Height > best.Value.Width * best.Value.Height) best = rect;
        }
        if (best is { } b)
            _scene.NoticeWindow(new Vector2((float)(b.X + b.Width / 2), (float)(b.Y + b.Height / 2)));
    }

    // Window rects in scene DIPs; a change in them tells the scene the screen may look different.
    private List<Rect> CollectObstacles()
    {
        var result = new List<Rect>();
        if (PresentationSource.FromVisual(this) == null) return result;
        foreach (var r in WindowObstacles.Collect(new WindowInteropHelper(this).Handle))
        {
            var a = PointFromScreen(new Point(r.X, r.Y));
            var b = PointFromScreen(new Point(r.X + r.Width, r.Y + r.Height));
            var rect = new Rect(a, b);
            // Windows entirely off-screen don't matter (and would make layout comparisons noisy).
            if (rect.IntersectsWith(new Rect(0, 0, Width, Height))) result.Add(rect);
        }
        return result;
    }

    // Busyness probe in scene DIPs. The screen is captured lazily, at most once per call to
    // PlanRoam, and only if the scene actually needs to look at pixels. A spot only counts as
    // plain if it is plain in this capture and the previous one and did not change in between,
    // so scrolling or animated content is avoided. Without a recent previous capture the probe
    // returns NaN ("ask again next check"). The toy itself is left out of the capture.
    private Func<Vector2, float, float> MakeBusynessProbe(double now)
    {
        ScreenCapture? shot = null, earlier = null;
        bool tried = false;
        return (c, half) =>
        {
            if (!tried)
            {
                tried = true;
                if (PresentationSource.FromVisual(this) == null) return 1;
                var tl = PointToScreen(new Point(0, 0));
                var br = PointToScreen(new Point(ActualWidth, ActualHeight));
                var hwnd = new WindowInteropHelper(this).Handle;
                bool hidden = SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
                shot = ScreenCapture.Grab(new Int32Rect((int)tl.X, (int)tl.Y,
                                                        (int)(br.X - tl.X), (int)(br.Y - tl.Y)));
                if (hidden) SetWindowDisplayAffinity(hwnd, WDA_NONE);
                if (now - _prevShotT <= MaxShotGap) earlier = _prevShot;
                _prevShot = shot;
                _prevShotT = now;
            }
            if (shot == null) return 1;
            if (earlier == null) return float.NaN;

            var p = PointToScreen(new Point(c.X, c.Y));
            double scale = PointToScreen(new Point(c.X + 1, c.Y)).X - p.X; // device pixels per DIP
            double h = half * scale, r = 0;
            return Math.Max(Math.Max(shot.Busyness(p.X, p.Y, h, r), earlier.Busyness(p.X, p.Y, h, r)),
                            shot.Changed(earlier, p.X, p.Y, h, r));
        };
    }

    private const uint WDA_NONE = 0, WDA_EXCLUDEFROMCAPTURE = 0x11;
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);

    // Keep clicks on the toy from stealing focus from the app being used.
    private void MakeNoActivate()
    {
        const int GWL_EXSTYLE = -20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;
        var hwnd = new WindowInteropHelper(this).Handle;
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
