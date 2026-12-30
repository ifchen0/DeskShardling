using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using static DeskShardling.Win32;

namespace DeskShardling;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Asset generation: render the icon and exit without showing the toy.
        if (args.Length >= 2 && args[0] == "--stir-test")
        {
            SceneTests.Run(args[1]);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--bounce-test")
        {
            SceneTests.RunBounce(args[1]);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--drag-test")
        {
            SceneTests.RunDrag(args[1]);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--lift-test")
        {
            SceneTests.RunLift(args[1]);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--eyes-test")
        {
            SceneTests.RunEyes(args[1]);
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--husk-visit-test")
        {
            SceneTests.RunHuskVisit();
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--drag-husk-test")
        {
            SceneTests.RunDragHusks();
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--fit-test")
        {
            SceneTests.RunFit();
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--edge-stay-test")
        {
            SceneTests.RunEdgeStay(args.Skip(1).Select(int.Parse).ToArray());
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--toss-test")
        {
            SceneTests.RunToss(args[1]);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--husk-test")
        {
            SceneTests.RunHusks(args[1]);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--figure-test")
        {
            SceneTests.RunFigures(args[1]);
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--deed-test")
        {
            SceneTests.RunDeeds();
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--weather-test")
        {
            SceneTests.RunWeather();
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--figure-set")
        {
            SceneTests.RunFigureSet(args[1]);
            return 0;
        }
        if (args.Length >= 3 && args[0] == "--figure-gather")
        {
            SceneTests.RunFigureGather(args[1], args[2]);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--figure-fetch")
        {
            SceneTests.RunFigureFetch(args[1], args.Length > 2 ? args[2..] : FigureStore.Shuffled().Take(8)).GetAwaiter().GetResult();
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--hot-test")
        {
            SceneTests.RunHot(args[1]);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--husk-gif")
        {
            SceneTests.RunHuskGif(args[1]);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--water-sheet")
        {
            SceneTests.RunWaterSheet(args[1]);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--crack-test")
        {
            SceneTests.RunCracks(args[1]);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--health-dump")
        {
            SystemHealth.Dump(args[1]);
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--look-cost")
        {
            LookCostTest.RunAll();
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--export-icon")
        {
            IconExport.Run(args.Length >= 2 ? args[1] : "assets");
            return 0;
        }
        // Check how a notes folder comes out: every quote it would yield, written to a text file.
        if (args.Length >= 3 && args[0] == "--dump-quotes")
        {
            var quotes = NoteQuotes.ScanNow(args[1], Settings.Load().Exclude);
            File.WriteAllLines(args[2], quotes.Select(q => $"[{q.Source}] {q.Text.Replace("\n", " ⏎ ")}"));
            return 0;
        }
        // Try a run of Claude's remarks with the settings as they are, without the toy: results to a text file.
        if (args.Length >= 2 && args[0] == "--ask-picks")
        {
            var s = Settings.Load();
            var (picks, error) = ClaudePicks.Run(s.UseNotes ? s.NotesFolder : null, s.Exclude.ToArray(), DateTime.Now);
            File.WriteAllLines(args[1], (picks ?? new()).Select(q => $"[{q.Source}] {q.Title}\n    {q.Key}\n    {q.Excerpt?.Replace("\n", "\n    ")}\n    → {q.Text}")
                                        .Append(error == null ? "" : $"error: {error}"));
            return 0;
        }
        // Check the rearranged shapes: a number of them, triangles in shape space, to a text file.
        if (args.Length >= 3 && args[0] == "--dump-morphs")
        {
            var rng = new Random(int.Parse(args[2]) * 7919);
            File.WriteAllLines(args[1], Enumerable.Range(0, int.Parse(args[2])).Select(_ =>
                string.Join(" ", (MorphShapes.Generate(rng) ?? new()).SelectMany(t => new[] { t.A, t.B, t.C })
                    .Select(v => FormattableString.Invariant($"{v.X:0.##},{v.Y:0.##},{v.Z:0.##}")))));
            return 0;
        }
        // Run by a Claude Code hook: hand the event on to the running toy and exit.
        if (args.Length >= 1 && args[0] == "--hook")
        {
            ClaudeFeed.Forward();
            return 0;
        }
        if (args.Length == 0 && ClaudeFeed.ForwardStray()) return 0;
        // Started by the previous version's update: assemble where that one broke apart.
        Vector2? at = null;
        if (args.Length >= 3 && args[0] == "--updated" &&
            float.TryParse(args[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x) &&
            float.TryParse(args[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float y))
            at = new Vector2(x, y);
        Log.CatchCrashes();
        bool updated = args.Length >= 1 && args[0] == "--updated";
        if (updated) Log.Write($"update: started as the new version ({string.Join(" ", args)})");
        bool chat = args.Contains("--chat");
        using var instance = SingleInstance.Claim(updated, chat);
        if (instance == null) return 0;
        using var w = new ToyWindow { StartAt = at };
        instance.Listen(w.AskSummon, w.AskChat);
        if (chat) w.AskChat();                          // not running yet: start, then open the chat window
        int code = w.Run();
        if (Updater.Updating) Log.Write($"update: previous version exited ({code})");
        return code;
    }
}

/// <summary>
/// The toy's window and frame loop. A topmost, click-through window covers every monitor but has no
/// redirection bitmap: its content is a DirectComposition visual, so Windows composes it straight from
/// the GPU (no per-frame copy back to memory as with layered windows). While whole, the shape is drawn
/// into a small swap chain moved by the visual's offset; while pieces fly, into a still one as large as they go.
/// The window catches the mouse only while the cursor is over the shape.
/// Scene coordinates are DIPs from the virtual screen's top-left, one scale (system DPI) on every monitor;
/// the app is per-monitor DPI aware so all Win32 coordinates are physical pixels.
/// </summary>
internal sealed partial class ToyWindow : IDisposable
{
    private const double DragThreshold = 5;
    private const double RoamCheckInterval = 2;         // seconds between window-coverage checks
    private const double MaxShotGap = 5;                // max age (s) of the capture used for comparison
    private const double SlowFrame = 1.0 / 30;          // repaint interval for in-place idle changes
    private const uint IdlePollMs = 50;                 // cursor / input polling while nothing moves
    private const int MenuFrameTimer = 1;               // drives frames while the context menu is open
    private const double AwayDay = 300;                 // seconds without input before it dozes off
    private const double AwayNight = 60;                // ... between midnight and 6 am
    private const float SmallMargin = 6;                // DIPs around the drawn extent in the small surface
    private const double WideRelease = 3;               // seconds unused before the pieces' surface is freed

    private readonly ToyScene _scene = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Queue<(double t, Vector2 p)> _trail = new();
    private readonly CpuLoad _cpu = new();
    private readonly GpuLoad _gpu = new();
    private readonly PagingLoad _paging = new();
    private const double GpuInterval = 10;              // seconds between GPU utilisation reads
    private double _lastGpuSample = double.NegativeInfinity;
    private float _gpuLoad;
    private readonly WndProc _wndProc;                  // kept alive: native code calls it
    private IntPtr _hwnd;
    private Graphics? _gfx;

    private float _scale = 1;                           // device pixels per DIP
    private Int32Rect _virtual;                         // virtual screen, device pixels
    private bool _clickThrough = true, _quit;

    private double _lastT, _lastRoamCheck, _lastCpuSample = double.NegativeInfinity, _lastPaint = double.NegativeInfinity;
    // Start-up stalls (setting up, the first paint) come before anything is on screen: until a couple of
    // frames have been painted each step counts as one frame, so the entrance isn't spent unseen.
    private const int WarmupPaints = 2;
    private int _paints;
    private ScreenCapture? _prevShot;                   // last capture, compared against to spot moving content
    private ScreenCapture? _spareShot;                  // the one before: its buffer takes the next capture
    private const double ShotKeep = 60;                 // seconds unused before both are released
    private double _prevShotT = double.NegativeInfinity;
    private bool _wasActive = true, _dirty = true;

    private uint _lastInputTick;
    private Vector2? _lastCursor;
    private bool _buttonWasDown;
    private double _cursorMovedAt = double.NegativeInfinity;
    // Slow mouse moves often send input that doesn't move the cursor a whole pixel; input this soon
    // after the cursor last moved is taken as mouse, not a keystroke.
    private const double KeyAfterMove = 0.3;
    private HashSet<IntPtr>? _knownWindows;

    private bool _pressed;
    private Vector2 _downPos, _grabOffset;

    public ToyWindow()
    {
        _wndProc = WindowProc;
        _scale = GetDpiForSystem() / 96f;
        _virtual = VirtualScreen();

        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            style = CS_DBLCLKS,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandle(null),
            hCursor = LoadCursor(IntPtr.Zero, IDC_ARROW),
            lpszClassName = "DeskShardling",
        };
        RegisterClassEx(ref wc);
        var (x, y, w, h) = WindowBounds();
        _hwnd = CreateWindowEx(
            WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED | WS_EX_TRANSPARENT,
            "DeskShardling", "DeskShardling", WS_POPUP, x, y, w, h, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        // Layered + transparent is what lets clicks fall through to other apps; alpha stays opaque.
        SetLayeredWindowAttributes(_hwnd, 0, 255, LWA_ALPHA);
        WTSRegisterSessionNotification(_hwnd, NOTIFY_FOR_THIS_SESSION); // unlock: see KeepOnTop
        _gfx = TryCreateGraphics();
        _scene.SampleBackdrop = SampleBackdrop;
        InitQuotes();
        InitClaude();
        RepairStartupPath();
    }

    /// <summary>
    /// The window covers the virtual screen, inset by 1 px: a topmost window exactly covering a monitor
    /// counts as a full-screen app, and Windows then switches on Do Not Disturb.
    /// </summary>
    private (int x, int y, int w, int h) WindowBounds() =>
        (_virtual.X + 1, _virtual.Y + 1, _virtual.Width - 2, _virtual.Height - 2);

    private static Int32Rect VirtualScreen() =>
        new(GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
            GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));

    // Fixed mapping between device pixels and scene DIPs.
    private Vector2 FromPx(double x, double y) => new((float)((x - _virtual.X) / _scale), (float)((y - _virtual.Y) / _scale));
    private Vector2 ToPx(double x, double y) => new((float)(_virtual.X + x * _scale), (float)(_virtual.Y + y * _scale));
    private Rect FromPx(Int32Rect r)
    {
        var a = FromPx(r.X, r.Y);
        return new Rect(a.X, a.Y, r.Width / _scale, r.Height / _scale);
    }
    private Rect SceneBounds => new(0, 0, _virtual.Width / _scale, _virtual.Height / _scale);

    /// <summary>Client-area mouse coordinates (lParam) to scene DIPs.</summary>
    private Vector2 FromClient(IntPtr lParam)
    {
        int x = (short)(lParam.ToInt64() & 0xFFFF), y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
        var (wx, wy, _, _) = WindowBounds();
        return FromPx(wx + x, wy + y);
    }

    public int Run()
    {
        InitLoopContext();
        BuildField();
        ResetPosition();
        if (StartAt is { } at && _scene.Field != null)
        {
            _scene.P = _scene.Field.Confine(at, _scene.BodyRadius).p;
            _scene.Intro();
        }
        _justUpdated = Updater.JustUpdated;             // before the old exe is cleaned up
        ShowWindow(_hwnd, SW_SHOWNA);

        while (!_quit)
        {
            while (PeekMessage(out var msg, IntPtr.Zero, 0, 0, PM_REMOVE))
            {
                if (msg.message == WM_QUIT) { _quit = true; break; }
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
            if (_quit) break;

            uint wait = Step();
            if (wait == 0) DwmFlush();          // one frame per composition
            else MsgWaitForMultipleObjects(0, IntPtr.Zero, false, wait, QS_ALLINPUT);
        }
        return 0;
    }

    // Exit from the menu plays a farewell (shatter and fade) before closing; other closes stay immediate.
    private const double ExitTimeout = 3;               // close regardless after this long
    private double _exitAt = -1;                        // clock time the farewell started, -1 if not leaving

    private void BeginExit()
    {
        if (_exitAt >= 0) return;
        DismissBubble(_clock.Elapsed.TotalSeconds);
        BreakPanel(PanelCenter, Vector2.Zero, sound: false);   // goes with the husks; the shape's own break is heard
        _scene.Leave();
        _exitAt = _clock.Elapsed.TotalSeconds;
        _dirty = true;
    }

    private bool _layerMoving;                          // the panel is sliding, or the bubble popping up or fading: set each pass

    /// <summary>One pass of the frame loop. Returns how long to wait before the next pass, in ms; 0 means
    /// a full-rate frame was painted and the caller should wait for composition.</summary>
    private uint Step()
    {
        double t = _clock.Elapsed.TotalSeconds;
        // A long stall (sleep, suspend) doesn't replay as motion; at start-up none does.
        Update(t, Math.Min(t - _lastT, _paints < WarmupPaints ? 1.0 / 60 : 0.25));
        _lastT = t;

        ClaudeTick(t);
        ChatTick(t);
        ScheduleTick(t);
        PicksNear(t);
        // Hidden for a full-screen app: nothing is drawn, and the panel and bubble wait (a remark due is said on return).
        if (_fsHidden) return IdlePollMs;
        _layerMoving = FadeIn(t);
        bool bubbleMoving = UpdatePanel(t);
        bubbleMoving |= UpdateBubble(t);

        // Repaint only when something changed; in-place idle changes at a lower rate.
        bool active = _scene.IsActive;
        _dirty |= active || _wasActive;
        _wasActive = active;
        bool full = _scene.FullRate;
        bool painted = false;
        if (_dirty && (full || t - _lastPaint >= SlowFrame))
        {
            painted = Paint(t);
            if (painted && _paints < WarmupPaints) _paints++;
            _dirty = !painted;
            if (painted) _lastPaint = t;
        }

        try { _gfx?.CommitIfNeeded(); } catch (SharpGenException) { }   // bubble moves without a repaint

        // A layer sliding or popping goes with the screen's own frames: a timer is late and uneven, and shows.
        if (painted && full || _layerMoving) return 0;
        if (bubbleMoving) return 16;
        if (_dirty || active) return (uint)Math.Max(1, (SlowFrame - (t - _lastPaint)) * 1000);
        return IdlePollMs;
    }

    private void Update(double t, double dt)
    {
        if (_exitAt >= 0 && (_scene.Left || t - _exitAt > ExitTimeout))
        {
            DestroyWindow(_hwnd);
            return;
        }
        UpdateInstall(t);
        if (_scene.Field == null) return;

        var cursor = ReadCursor();
        TrackInput(cursor);
        TrackShake(t, cursor);
        if (_summonAsked && cursor is { } here)
        {
            _summonAsked = false;
            RevealForSummon();
            _scene.Summon(here);
            _wasActive = true;
        }
        if (_chatAsked)
        {
            _chatAsked = false;
            OpenChatAsked();
        }
        _scene.Cursor = cursor;
        UpdateClickThrough(cursor);

        FirePendingPoke(t);
        if (!_fsHidden && _scene.ReadyToRoam && t - _lastRoamCheck > RoamCheckInterval)
        {
            _lastRoamCheck = t;
            _scene.PlanRoam(CollectObstacles(), MakeBusynessProbe(t, out var clutter), clutter);
        }
        // Screen captures are only compared within a few seconds; between roaming checks
        // (asleep, gone, visiting, long settled) give the memory back.
        if (_prevShot != null && t - _prevShotT > ShotKeep)
        {
            _prevShot = _spareShot = null;
            GC.Collect();                               // large arrays: return them now, not at some later full GC
        }

        // Fixed-size substeps keep the physics stable when polling slowly while idle.
        // Hidden for a full-screen app: the scene stands still (no unseen acts, no boredom), as it was when it went.
        if (!_fsHidden)
            for (double left = dt; left > 1e-6; left -= 1.0 / 30)
                _scene.Step(Math.Min(left, 1.0 / 30));

        if (t - _lastCpuSample >= 1)
        {
            _lastCpuSample = t;
            _cpu.Sample();
            // GPU utilisation is costly to read (hundreds of counters), so only every few seconds;
            // the glow fades slowly anyway. Not while hidden for a full-screen app: no glow to show.
            if (t - _lastGpuSample >= GpuInterval && !_fsHidden)
            {
                _lastGpuSample = t;
                if (_gpu.Sample() is { } g) _gpuLoad = g;
            }
            if (_cpu.Average is { } load) _scene.SetLoad(MathF.Max(load, _gpuLoad));
            if (MemoryLoad.Read() is { } mem) _scene.SetMemoryLoad(mem);
            _paging.Sample();
            if (_paging.Average is { } paging) _scene.SetPagingRate(paging);
            NoticeNewWindows();
            if (t >= _topCheckAt && !_fsHidden)
            {
                _topCheckAt = t + TopCheckInterval;
                KeepOnTop();
            }
            QuotesTick(t);
            UpdatesTick(t);
            if (t >= _sizeSaveAt)
            {
                _sizeSaveAt = double.PositiveInfinity;
                _settings.Size = _scene.UserSize;
                SaveSettings();
            }
        }
    }

    private double _gfxRetryAt;

    /// <summary>Graphics objects, or null if they can't be made right now (e.g. mid GPU reset).</summary>
    private Graphics? TryCreateGraphics()
    {
        try { return new Graphics(_hwnd, _scale); }
        catch (SharpGenException) { return null; }
    }

    private bool Paint(double t)
    {
        if (_gfx == null)
        {
            if (t < _gfxRetryAt) return false;
            _gfx = TryCreateGraphics();
            if (_gfx == null) { _gfxRetryAt = t + 1; return false; }
        }
        try
        {
            _gfx.Paint(_scene, _virtual, t);
            return true;
        }
        catch (SharpGenException)
        {
            // Device lost (driver update, GPU reset, display change): drop everything and rebuild
            // shortly; the reset may still be in progress.
            try { _gfx.Dispose(); } catch (SharpGenException) { }
            _gfx = null;
            _panel = _panelRemark = null;
            _bubble = null;                             // its surface went with the device
            _gfxRetryAt = t + 0.5;
            return false;
        }
    }

    /// <summary>Catch the mouse only over the shape (or while holding it); elsewhere clicks fall through.</summary>
    /// <summary>
    /// Let clicks fall through everywhere now. Needed before a modal dialog: the frame loop (which
    /// normally keeps this in step with the cursor) pauses while it is open, and this window covers
    /// every monitor, so it would otherwise swallow clicks meant for other apps.
    /// </summary>
    private void ForceClickThrough()
    {
        if (_clickThrough) return;
        _clickThrough = true;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64() | WS_EX_TRANSPARENT));
    }

    private void UpdateClickThrough(Vector2? cursor)
    {
        // Also while a click waits for a possible second one, so the second can't fall through.
        bool over = _pressed || _pendingPoke != null || PanelJustSent ||
                    cursor is { } c && (_scene.HitTest(c) || BubbleHit(c) || PanelHit(c));
        if (over == !_clickThrough) return;
        _clickThrough = !over;
        long ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        ex = over ? ex & ~WS_EX_TRANSPARENT : ex | WS_EX_TRANSPARENT;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_MOUSEACTIVATE: return new IntPtr(MA_NOACTIVATE); // never steal focus from the app in use
            // The window spans the whole desktop and only stops letting clicks through while the cursor
            // is over the shape. That state can be stale (the loop was held up, say by the context menu),
            // so a click that lands off the shape is ignored rather than grabbing it from afar.
            case WM_LBUTTONDOWN:
                var p = FromClient(lParam);
                if (_slinging) return IntPtr.Zero;      // one button at a time
                if (_scene.HitTest(p)) OnDown(p, doubleClick: false);
                else if (BubbleHit(p)) ClickBubble(_clock.Elapsed.TotalSeconds);
                else if (PanelHit(p)) OnPanelDown(p, click: true);
                return IntPtr.Zero;
            case WM_LBUTTONDBLCLK:
                var q = FromClient(lParam);
                // The second click of a double-click on the shape counts even if it lands just off it.
                if (_scene.HitTest(q) || _pendingPoke != null) OnDown(q, doubleClick: true);
                else if (!BubbleHit(q) && PanelHit(q)) OnPanelDown(q, click: false);
                // On the bubble the first click already acted; a second one must not dismiss what that put up
                // (such as "Can't chat right now").
                return IntPtr.Zero;
            case WM_MOUSEMOVE: OnMove(FromClient(lParam)); return IntPtr.Zero;
            case WM_LBUTTONUP: if (!_slinging) OnUp(FromClient(lParam)); return IntPtr.Zero;
            case WM_RBUTTONDOWN:
                var r = FromClient(lParam);
                if (!_pressed && _scene.State == ToyState.Intact && _scene.HitTest(r)) OnSlingDown(r);
                else if (PanelHit(r)) GlassSfx.KeepWarm();      // letting go breaks it
                return IntPtr.Zero;
            case WM_RBUTTONUP:
                var u = FromClient(lParam);
                if (_slinging) { if (OnSlingUp(u)) return IntPtr.Zero; }   // pulled and let go: no menu
                if (BubbleHit(u)) DismissBubble(_clock.Elapsed.TotalSeconds);   // send the bubble away
                else if (_panelGrab != null) { }        // held by the other button
                else if (!_scene.HitTest(u) && PanelHit(u)) SendPanelAway(u, _clock.Elapsed.TotalSeconds);
                else if (_scene.HitTest(u) || !PanelJustSent) ShowMenu();
                return IntPtr.Zero;
            case WM_TIMER when wParam.ToInt64() == MenuFrameTimer:
                uint wait = Step();                      // composition isn't waited for here: the timer paces it
                SetTimer(_hwnd, MenuFrameTimer, wait == 0 ? 1 : wait, IntPtr.Zero);
                return IntPtr.Zero;
            case WM_MOUSEWHEEL: OnWheel(wParam, lParam); return IntPtr.Zero;
            case WM_DISPLAYCHANGE: OnDisplaysChanged(); return IntPtr.Zero;
            case WM_DPICHANGED: OnDisplaysChanged(); return IntPtr.Zero; // keep covering every monitor, ignore the suggested rect
            case WM_SETTINGCHANGE:
                if (wParam.ToInt64() == SPI_SETWORKAREA) OnDisplaysChanged(); // taskbar moved or resized
                ApplyWater();                           // the accent colour may have changed (one registry read)
                break;
            case WM_DWMCOLORIZATIONCOLORCHANGED:
                ApplyWater();
                break;
            case WM_WTSSESSION_CHANGE:
                if (wParam.ToInt64() is WTS_SESSION_UNLOCK or WTS_CONSOLE_CONNECT) TopCheckSoon();
                break;
            case WM_POWERBROADCAST:
                if (wParam.ToInt64() == PBT_APMRESUMEAUTOMATIC) TopCheckSoon();
                break;
            case WM_DESTROY:
                WTSUnRegisterSessionNotification(_hwnd);
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private double _topCheckAt;
    private const double TopCheckInterval = 10;         // seconds between checks that it still floats on top
    private const double TopCheckDelay = 2;             // after unlock/resume/display change: Windows may still be rearranging

    /// <summary>
    /// Put the window back in the topmost band if it has dropped out of it. After unlock, resume or a
    /// monitor coming back, Windows can leave it among normal windows with WS_EX_TOPMOST still set,
    /// so the style bit can't be trusted: it is demoted if any window above it is not topmost.
    /// </summary>
    private void KeepOnTop()
    {
        var h = _hwnd;
        for (int i = 0; i < 1000; i++)                  // bounded: the z-order can change while walking it
        {
            h = GetWindow(h, GW_HWNDPREV);
            if (h == IntPtr.Zero) return;               // reached the top: every window above is topmost
            if ((GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) == 0) break;
        }
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>Check now and once more shortly, for a rearrangement that lands after the event.</summary>
    private void TopCheckSoon()
    {
        KeepOnTop();
        _topCheckAt = _clock.Elapsed.TotalSeconds + TopCheckDelay;
    }

    private double _sizeSaveAt = double.PositiveInfinity;

    /// <summary>
    /// Mouse wheel over the cube: about 10% bigger or smaller per notch, 0.5x to 2x. Saved a moment
    /// after the last notch, so a quick spin of the wheel writes the settings file once.
    /// </summary>
    private void OnWheel(IntPtr wParam, IntPtr lParam)
    {
        int delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
        int x = (short)(lParam.ToInt64() & 0xFFFF), y = (short)((lParam.ToInt64() >> 16) & 0xFFFF); // screen pixels
        if (!_scene.HitTest(FromPx(x, y))) return;
        _scene.ScaleSize(MathF.Pow(1.1f, delta / 120f));
        _sizeSaveAt = _clock.Elapsed.TotalSeconds + 1;
        _wasActive = true;
    }

    private void OnDown(Vector2 p, bool doubleClick)
    {
        GlassSfx.KeepWarm();                            // a click, throw or shot may sound next
        _scene.Interrupt();
        _scene.Played();
        _wasActive = true;
        if (doubleClick)
        {
            _pressed = false;
            _pendingPoke = null;                        // the first click's knock never happens
            // The chat takes over the double-click, unless it is already in view: then it shatters as before.
            if (ChatEnabled && !ChatSeenNow()) OpenChat();
            else _scene.Shatter((_scene.P - p) * 8, 700);
            return;
        }
        _pressed = true;
        _downPos = p;
        _grabOffset = _scene.P - p;
        _trail.Clear();
        _trail.Enqueue((_clock.Elapsed.TotalSeconds, p));
        SetCapture(_hwnd);
    }

    private void OnMove(Vector2 p)
    {
        if (_slinging) { OnSlingMove(p); return; }
        if (_panelGrab != null) { OnPanelMove(p); return; }
        if (!_pressed) return;
        double t = _clock.Elapsed.TotalSeconds;

        if (!_scene.Dragging && Vector2.Distance(p, _downPos) > DragThreshold && _scene.State == ToyState.Intact)
        {
            _scene.Dragging = _scene.PickedUp = true;
            _scene.Vel = Vector2.Zero;
        }
        if (!_scene.Dragging) return;

        _scene.DragTarget = p + _grabOffset;           // the body follows on a springy leash
        _trail.Enqueue((t, p));
        while (_trail.Count > 2 && t - _trail.Peek().t > 0.08) _trail.Dequeue();

        // Dragging rolls the shape in the direction of motion.
        var v = TrailVelocity(t, p);
        var target = new Vector3(v.Y, -v.X, 0) * 0.006f;
        _scene.W = Vector3.Lerp(_scene.W, target, 0.3f);
    }

    private void OnUp(Vector2 p)
    {
        if (_panelGrab != null) { OnPanelUp(p); return; }
        if (!_pressed) return;
        _pressed = false;
        ReleaseCapture();

        if (_scene.Dragging)
        {
            var v = TrailVelocity(_clock.Elapsed.TotalSeconds, p);
            _scene.Vel = Vector2.Clamp(v, new(-6000), new(6000));
            _scene.Dragging = _scene.PickedUp = false;
        }
        else if (_scene.State == ToyState.Intact)
        {
            // A click sends the cube off to another plain spot, but not yet: if it left now, the second
            // click of a double-click would miss it. Flinch at once (the wind-up), go once the wait is up.
            _scene.Flinch(p);
            // Capped well below Windows' usual 0.5 s, which feels sluggish; a slower second click
            // then just finds the cube gone, as two single clicks would.
            double wait = Math.Min(GetDoubleClickTime() / 1000.0, MaxClickWait);
            _pendingPoke = (p, _clock.Elapsed.TotalSeconds + wait);
        }
        else
        {
            _scene.Poke(p);                             // broken: pull the pieces back right away
        }
        _wasActive = true;
    }

    private (Vector2 at, double due)? _pendingPoke;     // a single click waiting to see if a second follows
    private const double MaxClickWait = 0.2;            // seconds a click waits for a second one

    private void FirePendingPoke(double t)
    {
        if (_pendingPoke is not { } pp || t < pp.due) return;
        _pendingPoke = null;
        if (_scene.State == ToyState.Intact && !_scene.Dragging)
            _scene.MoveAwayFrom(pp.at, CollectObstacles(), MakeBusynessProbe(t, out _, single: true));
        _wasActive = true;
    }

    private Vector2 TrailVelocity(double now, Vector2 p)
    {
        var (t0, p0) = _trail.Peek();
        double dt = now - t0;
        return dt > 0.005 ? (p - p0) / (float)dt : Vector2.Zero;
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        // Do something: say a line (see SayNow) or do a trick.
        AppendMenu(menu, MF_STRING | (Sulking ? MF_GRAYED : 0), MenuDo, Sulking ? "Do something (not in the mood)" : "Do something");
        AppendMenu(menu, MF_STRING | (Sulking || _said == null && _lastDeed == null ? MF_GRAYED : 0), MenuDoAgain, "Do that again");
        if (ChatEnabled) AppendMenu(menu, MF_STRING, MenuChatOpen, "Chat with Claude");
        // Every setting in one flat submenu, grouped: quotes, Claude activity, water, the app itself.
        var settings = CreatePopupMenu();
        AddQuotesItems(settings);
        AppendMenu(settings, MF_SEPARATOR, 0, null);
        AddClaudeItems(settings);
        AddChatItems(settings);
        AddScheduleItems(settings);
        AppendMenu(settings, MF_SEPARATOR, 0, null);
        AddWaterItems(settings);
        AppendMenu(settings, MF_SEPARATOR, 0, null);
        AddStartupMenu(settings);
        AddUpdateCheck(settings);
        AppendMenu(settings, MF_STRING, MenuSettings, "Open settings file");
        AppendMenu(menu, MF_POPUP, settings, "Settings");
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        AddUpdateOffer(menu);
        AppendMenu(menu, MF_STRING, MenuHelp, "Help...");
        AppendMenu(menu, MF_STRING, MenuExit, "Exit");
        GetCursorPos(out var pt);
        SetForegroundWindow(_hwnd); // lets the menu close when clicking elsewhere
        // The menu runs its own modal loop; a timer keeps the frame loop going underneath it.
        SetTimer(_hwnd, MenuFrameTimer, 1, IntPtr.Zero);
        int cmd = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.X, pt.Y, 0, _hwnd, IntPtr.Zero);
        KillTimer(_hwnd, MenuFrameTimer);
        PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        DestroyMenu(menu); // also destroys the submenus
        UpdateClickThrough(ReadCursor());   // the cursor has likely left the shape while the menu was open

        if (cmd == MenuExit) BeginExit();
        else if (cmd == MenuHelp) ShowHelp();
        else if (OnUpdateMenu(cmd)) { }
        else if (OnStartupMenu(cmd)) { }
        else if (OnWaterMenu(cmd)) { }
        else if (OnPicksMenu(cmd)) { }
        else if (OnChatMenu(cmd)) { }
        else if (OnScheduleMenu(cmd)) { }
        else OnQuoteMenu(cmd);
    }

    private const string HelpText =
        "Play with it\n" +
        "  • Click: it tumbles away.  Drag and let go: throw it.\n" +
        "  \u2022 Right-drag: pull back and let go to sling it.\n" +
        "  \u2022 Double-click: shatter it (or chat with Claude, if set).\n" +
        "  \u2022 Swipe past fast: spin it.  Mouse wheel: resize.\n" +
        "  \u2022 Lost it? Shake the mouse hard.\n" +
        "\n" +
        "What it shows\n" +
        "  \u2022 Glow: CPU/GPU load.  Liquid: memory in use.\n" +
        "\n" +
        "More (Claude Code, quotes, settings): github.com/" + Updater.Repo;

    /// <summary>A plain message box with the basics; the README has the rest. Modal, so the overlay lets clicks through first.</summary>
    private void ShowHelp()
    {
        ForceClickThrough();
        MessageBox(_hwnd, HelpText, $"DeskShardling {Updater.Current}", MB_OK | MB_ICONINFORMATION | MB_SETFOREGROUND);
    }

    /// <summary>Monitors added, removed or rearranged: re-cover them and keep the toy inside.</summary>
    private void OnDisplaysChanged()
    {
        // Scene coordinates are relative to the virtual screen's corner, which moves when a monitor is
        // added left of or above the others: keep the toy, and all it keeps in those coordinates (shards,
        // drops, where it walks to or comes home to), at the same spot on the real screen.
        var at = ToPx(_scene.P.X, _scene.P.Y);
        _virtual = VirtualScreen();
        var shift = FromPx(at.X, at.Y) - _scene.P;
        _scene.Shift(shift);
        _downPos += shift;                      // a press under way
        var (x, y, w, h) = WindowBounds();
        SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
        BuildField();
        ShiftPanel(shift);
        if (_scene.Field != null) _scene.P = _scene.Field.Confine(_scene.P, _scene.BodyRadius).p;
        _gfx?.ReleaseWide();                    // its size no longer matches
        _wasActive = _dirty = true;
        TopCheckSoon();
    }

    // Monitor work areas in scene DIPs.
    private void BuildField()
    {
        var areas = Monitors.WorkAreas().Select(FromPx).ToList();
        if (areas.Count == 0) return;
        _scene.Field = new Playfield(areas);
        GlassSfx.SpanLeft = (float)areas.Min(a => a.Left);
        GlassSfx.SpanRight = (float)areas.Max(a => a.Right);
    }

    private void ResetPosition()
    {
        if (_scene.Field == null) return;
        var home = _scene.Field.Primary;
        _scene.P = new Vector2((float)(home.Left + home.Width / 2), (float)(home.Top + home.Height / 3));
        _scene.Intro(); // assemble from scattered shards at the new spot
        _wasActive = true;
    }

    // The window only gets mouse events over the drawn shape, so poll the global cursor.
    private volatile bool _summonAsked, _chatAsked;

    /// <summary>The exe was started again while this copy runs: come over to the cursor. Any thread.</summary>
    public void AskSummon()
    {
        _summonAsked = true;
        PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>The exe was started with --chat (this copy or another): open the chat window. Any thread.</summary>
    public void AskChat()
    {
        _chatAsked = true;
        PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
    }

    private Vector2? ReadCursor() => GetCursorPos(out var pt) ? FromPx(pt.X, pt.Y) : null;

    /// <summary>
    /// Away / typing detection from input timing only. Input with the cursor still and no mouse
    /// button held (this frame or the last) is taken as a keystroke.
    /// </summary>
    private void TrackInput(Vector2? cursor)
    {
        if (UserInput.LastInputTick() is not { } tick) return;
        bool button = UserInput.MouseButtonDown();
        double now = _clock.Elapsed.TotalSeconds;
        if (cursor != _lastCursor) _cursorMovedAt = now;
        if (_lastInputTick != 0 && tick != _lastInputTick && cursor == _lastCursor && !button && !_buttonWasDown
            && now - _cursorMovedAt > KeyAfterMove)
        {
            _scene.KeyPressed();
            _lastKeyAt = now;
        }
        _lastInputTick = tick;
        _lastCursor = cursor;
        _buttonWasDown = button;

        // Late at night it dozes off sooner.
        double away = DateTime.Now.Hour < 6 ? AwayNight : AwayDay;
        _scene.SetUserAway(UserInput.SecondsSince(tick) > away);

        if (now - _hushCheckedAt >= HushCheckInterval)
        {
            _hushCheckedAt = now;
            bool known = SHQueryUserNotificationState(out int state) == 0;
            _scene.Hushed = known && state is QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE;
            UpdateFullScreenHide(known ? state : QUNS_ACCEPTS_NOTIFICATIONS);
        }
    }

    private const double HushCheckInterval = 1;         // seconds between full-screen / presentation checks
    private double _hushCheckedAt = double.NegativeInfinity;

    // Shake to find: the cursor swung back and forth many times in a moment, with no button held
    // (so selecting, dragging, and Windows' own shake-a-window-to-minimise don't count).
    private const double ShakeWindow = 1.5;             // seconds of cursor history considered
    private const int ShakeTurns = 7;                   // direction reversals needed within that time
    private const float ShakeLeg = 80;                  // DIPs each swing must travel to count
    private const double ShakeCooldown = 3;
    private readonly List<(double t, Vector2 p)> _shake = new();
    private double _shakeQuietUntil;

    private void TrackShake(double t, Vector2? cursor)
    {
        if (cursor is not { } c || UserInput.MouseButtonDown() || ShakeIsGame) { _shake.Clear(); return; }
        if (_shake.Count == 0 || _shake[^1].p != c) _shake.Add((t, c));
        while (_shake.Count > 0 && t - _shake[0].t > ShakeWindow) _shake.RemoveAt(0);
        if (t < _shakeQuietUntil || _shake.Count < ShakeTurns) return;

        if (Reversals(p => p.X) >= ShakeTurns || Reversals(p => p.Y) >= ShakeTurns)
        {
            _shake.Clear();
            _shakeQuietUntil = t + ShakeCooldown;
            RevealForSummon();
            _scene.Summon(c);
            _wasActive = true;
        }
    }

    /// <summary>
    /// Swings along one axis: each time the cursor turns back after travelling at least
    /// <see cref="ShakeLeg"/> from its last turning point, that is one reversal.
    /// </summary>
    private int Reversals(Func<Vector2, float> axis)
    {
        int turns = 0, dir = 0;
        float extreme = axis(_shake[0].p);
        foreach (var (_, p) in _shake)
        {
            float v = axis(p);
            if (dir >= 0 && v > extreme || dir <= 0 && v < extreme)
            {
                if (dir == 0 && MathF.Abs(v - extreme) >= ShakeLeg) dir = Math.Sign(v - extreme);
                if (dir != 0) extreme = v;              // still going the same way: push the turning point
            }
            else if (dir != 0 && MathF.Abs(v - extreme) >= ShakeLeg)
            {
                turns++;                                // came back far enough: a reversal
                dir = -dir;
                extreme = v;
            }
        }
        return turns;
    }

    /// <summary>Glance at the largest window that appeared since the last check.</summary>
    private void NoticeNewWindows()
    {
        var windows = WindowObstacles.CollectWithHandles(_hwnd);
        var known = _knownWindows;
        _knownWindows = windows.Select(w => w.Hwnd).ToHashSet();
        if (known == null) return; // first look: everything is "new"

        Rect? best = null;
        foreach (var (hwnd, r) in windows)
        {
            if (known.Contains(hwnd)) continue;
            var rect = FromPx(r);
            // Skip menus, tooltips and other small popups, and anything off-screen.
            if (rect.Width < 150 || rect.Height < 100 || !rect.IntersectsWith(SceneBounds)) continue;
            if (best == null || rect.Width * rect.Height > best.Value.Width * best.Value.Height) best = rect;
        }
        if (best is { } b)
            _scene.NoticeWindow(new Vector2((float)(b.X + b.Width / 2), (float)(b.Y + b.Height / 2)));
    }

    // Window rects in scene DIPs; a change in them tells the scene the screen may look different.
    private List<Rect> CollectObstacles() =>
        WindowObstacles.Collect(_hwnd).Select(FromPx).Where(r => r.IntersectsWith(SceneBounds)).ToList();

    // Busyness probe in scene DIPs. The screen is captured lazily, at most once per call to
    // PlanRoam, and only if the scene actually needs to look at pixels. A spot only counts as
    // plain if it is plain in this capture and the previous one and did not change in between,
    // so scrolling or animated content is avoided. Without a recent previous capture the probe
    // returns NaN ("ask again next check"). The toy itself is left out of the capture.
    // Bare desktop (no window, no desktop icon in the square) counts as plain without looking
    // at pixels, so a patterned wallpaper doesn't read as busy.
    // clutter: from the same captures, how much stands out from the main colour plus how much changed, to
    // compare spots that aren't plain.
    private Func<Vector2, float, float> MakeBusynessProbe(double now, out Func<Vector2, float, float> clutter, bool single = false)
    {
        ScreenCapture? shot = null, earlier = null;
        List<Int32Rect>? covers = null;
        bool tried = false;
        clutter = (c, half) => Judge(c, half, compare: true);
        return (c, half) => Judge(c, half, compare: false);

        float Judge(Vector2 c, float half, bool compare)
        {
            var p = ToPx(c.X, c.Y);
            double h = half * _scale, r = 0;
            if (covers == null)
            {
                covers = WindowObstacles.Collect(_hwnd);
                covers.AddRange(DesktopIcons.Collect());
            }
            if (!covers.Any(k => k.X < p.X + h && p.X - h < k.X + k.Width && k.Y < p.Y + h && p.Y - h < k.Y + k.Height))
                return 0;

            if (!tried)
            {
                tried = true;
                // Two captures alternate between two buffers: the new one overwrites the older.
                if (now - _prevShotT <= MaxShotGap) earlier = _prevShot;
                bool hidden = SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE);
                shot = ScreenCapture.Grab(_virtual, _spareShot);
                if (hidden) SetWindowDisplayAffinity(_hwnd, WDA_NONE);
                if (shot != null)
                {
                    _spareShot = _prevShot;
                    _prevShot = shot;
                    _prevShotT = now;
                }
            }
            if (shot == null) return 1;
            if (earlier == null)
                // single: an answer is needed now (a click), so judge this capture alone; moving
                // content may slip through, and the next routine check will move it off that.
                return single ? shot.Busyness(p.X, p.Y, h, r) : float.NaN;

            if (compare) return shot.Clutter(p.X, p.Y, h, r) + shot.Changed(earlier, p.X, p.Y, h, r);
            return Math.Max(Math.Max(shot.Busyness(p.X, p.Y, h, r), earlier.Busyness(p.X, p.Y, h, r)),
                            shot.Changed(earlier, p.X, p.Y, h, r));
        }
    }

    /// <summary>
    /// The main colour of the screen in a ring round the toy (centre and radius in DIPs), for the blend
    /// act; null when there is no clear main colour. One small capture, the toy itself left out.
    /// </summary>
    private Rgb? SampleBackdrop(Vector2 c, float radius)
    {
        var p = ToPx(c.X, c.Y);
        double hole = radius * _scale, half = hole * 1.8;
        // Clipped to the virtual screen: past its edge a capture reads black.
        int x0 = Math.Max(_virtual.X, (int)(p.X - half)), y0 = Math.Max(_virtual.Y, (int)(p.Y - half));
        int x1 = Math.Min(_virtual.X + _virtual.Width, (int)(p.X + half));
        int y1 = Math.Min(_virtual.Y + _virtual.Height, (int)(p.Y + half));
        var area = new Int32Rect(x0, y0, x1 - x0, y1 - y0);
        bool hidden = SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE);
        var shot = ScreenCapture.Grab(area);
        if (hidden) SetWindowDisplayAffinity(_hwnd, WDA_NONE);
        return shot?.Dominant(p.X, p.Y, half, hole, minShare: 0.3f);
    }

    public void Dispose()
    {
        _gfx?.Dispose();
        _claude?.Dispose();
        DisposeChat();
        _gpu.Dispose();
        _paging.Dispose();
        if (_hwnd != IntPtr.Zero && IsWindow(_hwnd)) DestroyWindow(_hwnd);
    }

    /// <summary>
    /// Direct3D / Direct2D / DirectComposition objects. Two swap chains: a small one following the whole
    /// shape (moved by the visual's offset, so position and content change together), and one covering where
    /// the pieces go (all of the window for the sling's arrow), created only while needed and freed a few seconds after.
    /// </summary>
    private sealed partial class Graphics : IDisposable
    {
        private readonly float _scale;
        private readonly ID3D11Device _d3d;
        private readonly IDXGIDevice _dxgi;
        private readonly IDXGIFactory2 _factory;
        private readonly ID2D1Factory1 _d2dFactory;
        private readonly ID2D1Device _d2d;
        private readonly ID2D1DeviceContext _dc;
        private readonly Renderer _renderer;
        private readonly IDCompositionDevice _comp;
        private readonly IDCompositionTarget _target;
        private readonly IDCompositionVisual _root, _visual, _bubbleVisual;
        private readonly IDCompositionEffectGroup _bubbleFade;
        private Surface? _small, _wide, _shown, _bubble;
        private Surface? _wideWas;                     // shown while the one replacing it gets ready
        private Int32Rect _wideAt, _wideWasAt;         // where they are, client pixels
        private double _wideLastUsed, _wideReadyAt;
        private const double WideSettle = 0.035;   // seconds a new wide surface (or a burst's layer) waits before showing
        private IDWriteFactory? _dwrite;                // created on the first bubble
        // Husks: one still layer each, under the shape, drawn once when it first shows.
        private readonly Dictionary<int, HuskLayer> _huskLayers = new();
        // Chips and drops in the air: a still layer per burst, above the shape, drawn each frame.
        private readonly Dictionary<int, BurstLayer> _burstLayers = new();

        private sealed class BurstLayer : IDisposable
        {
            public required IDCompositionVisual Visual;
            public required Surface Surface;
            public Vector2 Offset;                     // top-left, client pixels
            public double ReadyAt;                     // when it may show, see WideSettle
            public bool Shown;
            public void Dispose() { Visual.Dispose(); Surface.Dispose(); }
        }

        // A thrown paper plane: its own small layer, drawn each frame and moved along with it.
        private Surface? _flyerSurface;
        private IDCompositionVisual? _flyerVisual;
        private Vector2 _flyerOffset;                  // its layer's top-left, client pixels
        private Rect _flyerArea;                       // the flight it was made for, DIPs
        private int _flyerPendingId = -1;              // a landed plane's husk, kept hidden till its layer has been composed
        private double _flyerHandoffAt;
        private const double FlyerHandoff = 0.05;      // seconds

        private sealed class HuskLayer : IDisposable
        {
            public Vector2 Offset, From, At;            // where it was made (pixels, and the husk's centre) and where the husk is now
            public required IDCompositionVisual Visual;
            public required IDCompositionEffectGroup Fade;
            public required Surface Surface;
            public float Opacity = -1;
            public void Dispose() { Fade.Dispose(); Visual.Dispose(); Surface.Dispose(); }
        }
        private bool _uncommitted;

        private sealed class Surface : IDisposable
        {
            public required IDXGISwapChain1 Swap;
            public required ID2D1Bitmap1 Bitmap;
            public int Width, Height;
            public void Dispose() { Bitmap.Dispose(); Swap.Dispose(); }
        }

        public Graphics(IntPtr hwnd, float scale)
        {
            _scale = scale;
            D3D11.D3D11CreateDevice(null, Vortice.Direct3D.DriverType.Hardware, DeviceCreationFlags.BgraSupport,
                new[] { Vortice.Direct3D.FeatureLevel.Level_11_0, Vortice.Direct3D.FeatureLevel.Level_10_0 },
                out ID3D11Device? d3d).CheckError();
            _d3d = d3d!;
            _dxgi = _d3d.QueryInterface<IDXGIDevice>();
            _factory = DXGI.CreateDXGIFactory2<IDXGIFactory2>(false);
            _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>();
            _d2d = _d2dFactory.CreateDevice(_dxgi);
            _dc = _d2d.CreateDeviceContext(DeviceContextOptions.None);
            _dc.SetDpi(96 * scale, 96 * scale);         // draw in DIPs
            _renderer = new Renderer(_d2dFactory, _dc);

            _comp = DComp.DCompositionCreateDevice<IDCompositionDevice>(_dxgi);
            _comp.CreateTargetForHwnd(hwnd, true, out _target).CheckError();
            // Root holds the shape and, above it, the speech bubble.
            _comp.CreateVisual(out _root).CheckError();
            _comp.CreateVisual(out _visual).CheckError();
            _comp.CreateVisual(out _bubbleVisual).CheckError();
            _comp.CreateEffectGroup(out _bubbleFade).CheckError();
            _bubbleVisual.SetEffect(_bubbleFade);
            _root.AddVisual(_visual, true, null);
            _root.AddVisual(_bubbleVisual, true, _visual);
            AddPanelVisual();
            _target.SetRoot(_root);
            _comp.Commit();
        }

        private Surface CreateSurface(int w, int h)
        {
            var swap = _factory.CreateSwapChainForComposition(_d3d, new SwapChainDescription1
            {
                Width = (uint)w, Height = (uint)h, Format = Format.B8G8R8A8_UNorm, BufferCount = 2,
                BufferUsage = Usage.RenderTargetOutput, SwapEffect = SwapEffect.FlipSequential,
                AlphaMode = Vortice.DXGI.AlphaMode.Premultiplied, SampleDescription = new SampleDescription(1, 0),
                Scaling = Scaling.Stretch,
            });
            using var buffer = swap.GetBuffer<IDXGISurface>(0);
            var bitmap = _dc.CreateBitmapFromDxgiSurface(buffer, new BitmapProperties1(
                new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
                96 * _scale, 96 * _scale, BitmapOptions.Target | BitmapOptions.CannotDraw));
            return new Surface { Swap = swap, Bitmap = bitmap, Width = w, Height = h };
        }

        public void Paint(ToyScene scene, Int32Rect virt, double t)
        {
            Surface s;
            Vector2 offset;                            // surface top-left, window client pixels
            // A swap chain just made shows blank if put on screen before its first frame has been composed
            // (seen within one refresh): draw into it, but keep what is on screen (and any husk layer going
            // away) for a couple of refreshes first. The loop isn't paced by then, so this goes by time.
            if (scene.WideArea() is { } area)
            {
                var at = ToClient(area, virt);
                // One left over from before does if it isn't far too large; the one on screen does if it covers.
                bool covers = _wide != null && _wideAt.X <= at.X && _wideAt.Y <= at.Y &&
                              _wideAt.X + _wideAt.Width >= at.X + at.Width && _wideAt.Y + _wideAt.Height >= at.Y + at.Height;
                bool tooLarge = _shown != _wide && t >= _wideReadyAt && (long)_wideAt.Width * _wideAt.Height > 2L * at.Width * at.Height;
                if (_wide == null || !covers || tooLarge)
                {
                    if (_wide != null && _shown == _wide) { _wideWas = _wide; _wideWasAt = _wideAt; }
                    else _wide?.Dispose();
                    _wide = CreateSurface(at.Width, at.Height);
                    _wideAt = at;
                    _wideReadyAt = t + WideSettle;
                }
                _wideLastUsed = t;
                s = _wide;
                offset = new Vector2(_wideAt.X, _wideAt.Y);
            }
            else
            {
                if (_small == null)
                {
                    // Sized once for the largest the cube can be scaled to (still tiny).
                    int size = (int)MathF.Ceiling(2 * (ToyScene.MaxViewRadius + SmallMargin) * _scale);
                    _small = CreateSurface(size, size);
                }
                s = _small;
                // Whole pixels, so the surface maps 1:1 onto the screen; the shape keeps its sub-pixel position.
                var c = scene.ViewCenter * _scale;
                offset = new Vector2(MathF.Round(c.X - 1 - s.Width / 2f), MathF.Round(c.Y - 1 - s.Height / 2f));
                if (_wide != null && t - _wideLastUsed > WideRelease) ReleaseWide();
            }

            DrawShape(scene, s, offset, 1);
            bool fresh = s == _wide && t < _wideReadyAt;
            if (fresh && _wideWas != null) DrawShape(scene, _wideWas, new Vector2(_wideWasAt.X, _wideWasAt.Y), 0);
            if (!fresh)
            {
                if (_shown != s) { _visual.SetContent(s.Swap); _shown = s; }
                _wideWas?.Dispose();
                _wideWas = null;
                _visual.SetOffsetX(offset.X);
                _visual.SetOffsetY(offset.Y);
            }
            fresh |= SyncBursts(scene, virt, t);                            // what broke stays till its chips show
            SyncFlyer(scene, t, keepGone: fresh);                           // before the husks: a plane that landed swaps layers in one commit
            SyncHusks(scene, keepGone: fresh);
            _comp.Commit().CheckError();
            _uncommitted = false;
        }

        private void DrawShape(ToyScene scene, Surface s, Vector2 offset, uint sync)
        {
            // Scene DIPs -> surface DIPs: the window sits 1 px in from the virtual screen's corner.
            _dc.Target = s.Bitmap;
            _dc.BeginDraw();
            _dc.Clear(new Color4(0, 0, 0, 0));
            _dc.Transform = Matrix3x2.CreateTranslation(-(offset.X + 1) / _scale, -(offset.Y + 1) / _scale);
            scene.Draw(_renderer);
            _dc.EndDraw().CheckError();
            _dc.Target = null;
            s.Swap.Present(sync, PresentFlags.None).CheckError();
        }

        /// <summary>Scene DIPs to whole client pixels, nothing past the window's edges.</summary>
        private Int32Rect ToClient(Rect r, Int32Rect virt)
        {
            int x0 = (int)Math.Clamp(Math.Floor(r.Left * _scale - 1), 0, virt.Width - 3);
            int y0 = (int)Math.Clamp(Math.Floor(r.Top * _scale - 1), 0, virt.Height - 3);
            int x1 = (int)Math.Clamp(Math.Ceiling(r.Right * _scale - 1), x0 + 1, virt.Width - 2);
            int y1 = (int)Math.Clamp(Math.Ceiling(r.Bottom * _scale - 1), y0 + 1, virt.Height - 2);
            return new Int32Rect(x0, y0, x1 - x0, y1 - y0);
        }

        /// <summary>
        /// Draw each burst of chips or drops on its layer, and drop the layers of those gone. A layer never moves, so its
        /// frames can't come apart from its place. True while one is too new to show.
        /// </summary>
        private bool SyncBursts(ToyScene scene, Int32Rect virt, double t)
        {
            var bursts = scene.Bursts;
            if (_burstLayers.Count > 0)
                foreach (var id in _burstLayers.Keys.Where(id => !bursts.Any(b => b.Id == id)).ToList())
                {
                    if (_burstLayers[id].Shown) _root.RemoveVisual(_burstLayers[id].Visual);
                    _burstLayers[id].Dispose();
                    _burstLayers.Remove(id);
                }
            bool waiting = false;
            foreach (var b in bursts)
            {
                if (!_burstLayers.TryGetValue(b.Id, out var layer))
                {
                    var at = ToClient(b.Bounds, virt);
                    var surface = CreateSurface(at.Width, at.Height);
                    _comp.CreateVisual(out var visual).CheckError();
                    visual.SetContent(surface.Swap);
                    visual.SetOffsetX(at.X);
                    visual.SetOffsetY(at.Y);
                    layer = new BurstLayer { Visual = visual, Surface = surface, Offset = new Vector2(at.X, at.Y), ReadyAt = t + WideSettle };
                    _burstLayers[b.Id] = layer;
                }
                _dc.Target = layer.Surface.Bitmap;
                _dc.BeginDraw();
                _dc.Clear(new Color4(0, 0, 0, 0));
                _dc.Transform = Matrix3x2.CreateTranslation(-(layer.Offset.X + 1) / _scale, -(layer.Offset.Y + 1) / _scale);
                scene.DrawBurst(_renderer, b);
                _dc.EndDraw().CheckError();
                _dc.Target = null;
                layer.Surface.Swap.Present(0, PresentFlags.None).CheckError();
                if (layer.Shown) continue;
                if (t < layer.ReadyAt) { waiting = true; continue; }
                _root.AddVisual(layer.Visual, true, _visual);   // over the shape, under the bubble
                layer.Shown = true;
            }
            return waiting;
        }

        /// <summary>
        /// Give each husk its layer (drawn once), drop the layers of husks gone (unless <paramref name="keepGone"/>:
        /// the shape's own switch to a new surface waits a frame), follow their fade-in.
        /// </summary>
        private void SyncHusks(ToyScene scene, bool keepGone)
        {
            var husks = scene.Husks;
            if (_huskLayers.Count > 0 && !keepGone)
                foreach (var id in _huskLayers.Keys.Where(id => !husks.Any(h => h.Id == id)).ToList())
                {
                    _root.RemoveVisual(_huskLayers[id].Visual);
                    _huskLayers[id].Dispose();
                    _huskLayers.Remove(id);
                }
            foreach (var h in husks)
            {
                if (!_huskLayers.TryGetValue(h.Id, out var layer))
                {
                    // Whole pixels, like the small surface; scene DIPs -> client pixels is x * scale - 1.
                    var b = h.Bounds;
                    var offset = new Vector2(MathF.Floor((float)b.X * _scale - 1), MathF.Floor((float)b.Y * _scale - 1));
                    int w = Math.Max(1, (int)MathF.Ceiling((float)b.Right * _scale - 1 - offset.X));
                    int ht = Math.Max(1, (int)MathF.Ceiling((float)b.Bottom * _scale - 1 - offset.Y));
                    var s = CreateSurface(w, ht);
                    _dc.Target = s.Bitmap;
                    _dc.BeginDraw();
                    _dc.Clear(new Color4(0, 0, 0, 0));
                    _dc.Transform = Matrix3x2.CreateTranslation(-(offset.X + 1) / _scale, -(offset.Y + 1) / _scale);
                    scene.DrawHusk(_renderer, h);
                    _dc.EndDraw().CheckError();
                    _dc.Target = null;
                    s.Swap.Present(1, PresentFlags.None).CheckError();

                    _comp.CreateVisual(out var visual).CheckError();
                    _comp.CreateEffectGroup(out var fade).CheckError();
                    visual.SetEffect(fade);
                    visual.SetContent(s.Swap);
                    visual.SetOffsetX(offset.X);
                    visual.SetOffsetY(offset.Y);
                    _root.AddVisual(visual, false, _visual);   // under the shape
                    layer = new HuskLayer { Visual = visual, Fade = fade, Surface = s, Offset = offset, At = h.Center, From = h.Center };
                    _huskLayers[h.Id] = layer;
                }
                if (layer.At != h.Center)
                {
                    // Pushed: the layer slides, not drawn again; on whole pixels, or its lines would blur.
                    var o = layer.Offset + (h.Center - layer.From) * _scale;
                    layer.Visual.SetOffsetX(MathF.Round(o.X));
                    layer.Visual.SetOffsetY(MathF.Round(o.Y));
                    layer.At = h.Center;
                }
                float opacity = h.Id == _flyerPendingId ? 0 : h.Opacity;
                if (layer.Opacity != opacity)
                {
                    layer.Fade.SetOpacity(opacity);
                    layer.Opacity = opacity;
                }
            }
        }

        /// <summary>
        /// The thrown plane's layer. It covers the whole flight (known before the throw) and never moves:
        /// a new frame and a move of a layer don't always reach the screen in the same refresh, and when
        /// they don't the plane shows a step off. It is made when the throw is planned, so it has been
        /// composed by the time the plane leaves. Once landed, the husk's own layer takes over after it
        /// has been composed too (hidden till then), else the plane would blink out.
        /// </summary>
        private void SyncFlyer(ToyScene scene, double t, bool keepGone)
        {
            var area = scene.FlyerArea;
            if (area is { } a && (_flyerSurface == null || _flyerArea != a))
            {
                DropFlyer();
                _flyerOffset = new Vector2(MathF.Floor((float)a.X * _scale - 1), MathF.Floor((float)a.Y * _scale - 1));
                int w = Math.Max(1, (int)MathF.Ceiling((float)a.Right * _scale - 1 - _flyerOffset.X));
                int ht = Math.Max(1, (int)MathF.Ceiling((float)a.Bottom * _scale - 1 - _flyerOffset.Y));
                _flyerSurface = CreateSurface(w, ht);
                _comp.CreateVisual(out _flyerVisual).CheckError();
                _flyerVisual.SetContent(_flyerSurface.Swap);
                _flyerVisual.SetOffsetX(_flyerOffset.X);
                _flyerVisual.SetOffsetY(_flyerOffset.Y);
                _root.AddVisual(_flyerVisual, false, _visual);  // under the shape, over the husks
                _flyerArea = a;
                DrawFlyer(scene, null);
            }
            if (scene.FlyerHusk is { } h) { DrawFlyer(scene, h); return; }
            if (_flyerVisual == null || area != null) return;
            if (scene.Husks.Any(x => x.Id == scene.LandedFlyerId))
            {
                // Hide the husk's own layer from the frame it is made (it is made after this, in SyncHusks).
                if (_flyerPendingId != scene.LandedFlyerId) { _flyerPendingId = scene.LandedFlyerId; _flyerHandoffAt = t + FlyerHandoff; return; }
                if (t < _flyerHandoffAt) return;
            }
            if (keepGone) return;                       // broken: its chips not on screen yet
            DropFlyer();
        }

        /// <summary>
        /// Drop the plane's layer, and with it any hold on a landed husk's own layer, which shows in the
        /// same commit (were the scene to go still before the handoff, a new throw ends it here).
        /// </summary>
        private void DropFlyer()
        {
            _flyerPendingId = -1;
            if (_flyerVisual != null) { _root.RemoveVisual(_flyerVisual); _flyerVisual.Dispose(); _flyerVisual = null; }
            _flyerSurface?.Dispose();
            _flyerSurface = null;
        }

        /// <summary>Draw <paramref name="h"/> (or nothing) on the plane's layer.</summary>
        private void DrawFlyer(ToyScene scene, Husk? h)
        {
            var s = _flyerSurface!;
            _dc.Target = s.Bitmap;
            _dc.BeginDraw();
            _dc.Clear(new Color4(0, 0, 0, 0));
            _dc.Transform = Matrix3x2.CreateTranslation(-(_flyerOffset.X + 1) / _scale, -(_flyerOffset.Y + 1) / _scale);
            if (h != null) scene.DrawHusk(_renderer, h);
            _dc.EndDraw().CheckError();
            _dc.Target = null;
            s.Swap.Present(0, PresentFlags.None).CheckError();
        }

        private IDCompositionEffectGroup? _wholeFade;   // on the root only while the whole window fades in

        /// <summary>Opacity of everything drawn, committed now; null takes the fade off the root again.</summary>
        public void SetWholeOpacity(float? opacity)
        {
            if (opacity is { } a)
            {
                if (_wholeFade == null)
                {
                    _comp.CreateEffectGroup(out _wholeFade).CheckError();
                    _root.SetEffect(_wholeFade);
                }
                _wholeFade.SetOpacity(Math.Clamp(a, 0, 1));
            }
            else
            {
                if (_wholeFade == null) return;
                _root.SetEffect(null);
                _wholeFade.Dispose();
                _wholeFade = null;
            }
            _comp.Commit().CheckError();
        }

        /// <summary>Apply bubble moves / fades that no shape repaint has committed this frame.</summary>
        public void CommitIfNeeded()
        {
            if (!_uncommitted) return;
            _comp.Commit().CheckError();
            _uncommitted = false;
        }

        public const float BubbleTail = 9;              // DIPs from the box to the tail's tip
        private const float BubblePad = 11, BubbleGapText = 4, BubbleMaxText = 260;
        private IDWriteTextLayout? _bodyLayout, _captionLayout;
        private int _bodyLength;
        private ID2D1SolidColorBrush? _textBrush, _hiddenBrush;
        private Rgb _bubbleTint;
        private Vector2 _bubbleBox;                     // DIPs, without the tail
        private float _bodyHeight;
        private (int chars, bool caption, float tailX, bool tailDown) _bubbleDrawn;

        /// <summary>
        /// Lay out a speech bubble for <paramref name="q"/> and make its surface; nothing shows until
        /// <see cref="DrawBubble"/> and <see cref="PlaceBubble"/>. Returns the box size in DIPs (tail excluded).
        /// With <paramref name="keepShown"/> it replaces a bubble on screen in one commit, without a blank frame.
        /// </summary>
        public Vector2 StartBubble(Quote q, Rgb tint, bool keepShown = false)
        {
            HideBubble(commit: !keepShown);
            _dwrite ??= DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);
            // The UI language picks the fallback font for CJK and other scripts.
            string locale = System.Globalization.CultureInfo.CurrentUICulture.Name;
            using var bodyFormat = _dwrite.CreateTextFormat("Segoe UI", null, FontWeight.Normal, FontStyle.Normal, FontStretch.Normal, 13.5f, locale);
            using var captionFormat = _dwrite.CreateTextFormat("Segoe UI", null, FontWeight.Normal, FontStyle.Normal, FontStretch.Normal, 10, locale);
            bodyFormat.WordWrapping = WordWrapping.Wrap;
            captionFormat.WordWrapping = WordWrapping.Wrap;

            _bodyLayout = _dwrite.CreateTextLayout(q.Text, bodyFormat, BubbleMaxText, 1000);
            _bodyLength = q.Text.Length;
            int nl = q.Text.IndexOf('\n');
            if (nl > 0) _bodyLayout.SetFontWeight(FontWeight.SemiBold, new TextRange(0, (uint)nl)); // a term over its meaning
            // Typewriter: all text starts with an invisible brush; revealed ranges get the text brush.
            _hiddenBrush = _renderer.NewBrush(new Rgb(0, 0, 0), 0);
            _textBrush = _renderer.NewBrush(new Rgb(240, 243, 247), 1);
            _bodyLayout.SetDrawingEffect(_hiddenBrush, new TextRange(0, (uint)q.Text.Length));
            // A remark whose source is up in the panel needs no caption.
            if (q.Title == null) _captionLayout = _dwrite.CreateTextLayout(q.Source, captionFormat, BubbleMaxText, 100);

            var bm = _bodyLayout.Metrics;
            var (cw, ch) = _captionLayout?.Metrics is { } cm ? (cm.Width, BubbleGapText + cm.Height) : (0f, 0f);
            _bodyHeight = bm.Height;
            _bubbleBox = new Vector2(MathF.Ceiling(MathF.Max(bm.Width, cw) + 2 * BubblePad),
                                     MathF.Ceiling(bm.Height + ch + 2 * BubblePad));
            _bubbleTint = tint;
            _bubble = CreateSurface((int)MathF.Ceiling(_bubbleBox.X * _scale), (int)MathF.Ceiling((_bubbleBox.Y + BubbleTail) * _scale));
            _bubbleDrawn = (-1, false, float.NaN, false);

            if (!keepShown) _bubbleFade.SetOpacity(0);
            _bubbleVisual.SetContent(_bubble.Swap);
            _uncommitted = true;
            return _bubbleBox;
        }

        /// <summary>
        /// Draw the bubble with the first <paramref name="chars"/> characters showing, the source line once
        /// <paramref name="caption"/>, and the tail at <paramref name="tailX"/> (DIPs from the box's left)
        /// pointing down to the shape, or up when the bubble sits below it. Skipped when nothing changed.
        /// </summary>
        public void DrawBubble(int chars, bool caption, float tailX, bool tailDown)
        {
            if (_bubble == null || _bodyLayout == null) return;
            if (_bubbleDrawn == (chars, caption, tailX, tailDown)) return;
            if (chars > _bubbleDrawn.chars && chars > 0) _bodyLayout.SetDrawingEffect(_textBrush, new TextRange(0, (uint)chars));
            else if (chars < _bubbleDrawn.chars && chars < _bodyLength)     // shown again from fewer (the thinking dots)
                _bodyLayout.SetDrawingEffect(_hiddenBrush, new TextRange((uint)chars, (uint)(_bodyLength - chars)));
            _bubbleDrawn = (chars, caption, tailX, tailDown);

            float top = tailDown ? 0 : BubbleTail;
            _dc.Target = _bubble.Bitmap;
            _dc.BeginDraw();
            _dc.Clear(new Color4(0, 0, 0, 0));
            _dc.Transform = Matrix3x2.Identity;
            _renderer.Opacity = 1;
            // Dark glass tinted like the water, with a light rim: readable on any background. The tint is
            // kept faint, so even a white water colour leaves the box dark enough for the white text.
            _renderer.SpeechBubble(new Rect(0.5, top + 0.5, _bubbleBox.X - 1, _bubbleBox.Y - 1), 10, tailX, BubbleTail - 0.5f, tailDown,
                                   new Rgb(20, 24, 30), 0.80f, _bubbleTint, 0.20f, new Rgb(255, 255, 255), 0.45f);
            _renderer.Text(_bodyLayout, new Vector2(BubblePad, top + BubblePad), new Rgb(240, 243, 247), 1);
            if (caption && _captionLayout != null)
                _renderer.Text(_captionLayout, new Vector2(BubblePad, top + BubblePad + _bodyHeight + BubbleGapText), new Rgb(175, 183, 195), 0.55f);
            _dc.EndDraw().CheckError();
            _dc.Target = null;
            _bubble.Swap.Present(1, PresentFlags.None).CheckError();
        }

        /// <summary>
        /// Position the bubble surface (top-left, window client pixels), its opacity, and a scale about
        /// <paramref name="pivot"/> (surface pixels: the tail's tip, so it pops out of the shape).
        /// </summary>
        public void PlaceBubble(Vector2 offset, float opacity, float scale, Vector2 pivot)
        {
            if (_bubble == null) return;
            _bubbleVisual.SetOffsetX(offset.X);
            _bubbleVisual.SetOffsetY(offset.Y);
            var m = Matrix3x2.CreateScale(scale, pivot);
            _bubbleVisual.SetTransform(ref m);
            _bubbleFade.SetOpacity(Math.Clamp(opacity, 0, 1));
            _uncommitted = true;
        }

        public void HideBubble(bool commit = true)
        {
            if (_bubble == null) return;
            _bubbleVisual.SetContent(null);
            if (commit) _comp.Commit();
            else _uncommitted = true;
            _bubble.Dispose();
            _bubble = null;
            _bodyLayout?.Dispose(); _bodyLayout = null;
            _captionLayout?.Dispose(); _captionLayout = null;
            _textBrush?.Dispose(); _textBrush = null;
            _hiddenBrush?.Dispose(); _hiddenBrush = null;
        }

        /// <summary>Free the pieces' surface (memory) once the pieces are back together.</summary>
        public void ReleaseWide()
        {
            if (_wide == null) return;
            _wideWas?.Dispose();
            if (_shown == _wide || _wideWas != null) { _visual.SetContent(null); _shown = null; _comp.Commit(); }
            _wide.Dispose();
            _wide = _wideWas = null;
        }

        public void Dispose()
        {
            _small?.Dispose();
            _wide?.Dispose();
            _wideWas?.Dispose();
            _flyerVisual?.Dispose();
            _flyerSurface?.Dispose();
            foreach (var l in _huskLayers.Values) l.Dispose();
            foreach (var l in _burstLayers.Values) l.Dispose();
            HideBubble();
            DisposePanel();
            _dwrite?.Dispose();
            _wholeFade?.Dispose();
            _bubbleFade.Dispose();
            _bubbleVisual.Dispose();
            _visual.Dispose();
            _root.Dispose();
            _target.Dispose();
            _comp.Dispose();
            _renderer.Dispose();
            _dc.Dispose();
            _d2d.Dispose();
            _d2dFactory.Dispose();
            _factory.Dispose();
            _dxgi.Dispose();
            _d3d.Dispose();
        }
    }
}

internal static class Win32
{
    public const int WS_POPUP = unchecked((int)0x80000000);
    public const int WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000;
    public const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000, WS_EX_NOACTIVATE = 0x08000000;
    public const int CS_DBLCLKS = 0x8, IDC_ARROW = 32512;
    public const int GWL_EXSTYLE = -20, SW_SHOWNA = 8, LWA_ALPHA = 2, MA_NOACTIVATE = 3;
    public const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;
    public const uint PM_REMOVE = 1, QS_ALLINPUT = 0x4FF;
    public const uint WM_TIMER = 0x113;
    public const uint WM_NULL = 0, WM_DESTROY = 0x2, WM_SETTINGCHANGE = 0x1A, WM_QUIT = 0x12, WM_MOUSEACTIVATE = 0x21;
    public const uint WM_DISPLAYCHANGE = 0x7E, WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202;
    public const uint WM_LBUTTONDBLCLK = 0x203, WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205, WM_MOUSEWHEEL = 0x20A;
    public const long SPI_SETWORKAREA = 0x2F;
    public const uint MF_STRING = 0, MF_GRAYED = 0x1, MF_CHECKED = 0x8, MF_POPUP = 0x10, MF_SEPARATOR = 0x800, TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 0x2;
    public const int QUNS_BUSY = 2, QUNS_RUNNING_D3D_FULL_SCREEN = 3, QUNS_PRESENTATION_MODE = 4, QUNS_ACCEPTS_NOTIFICATIONS = 5;
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint GW_HWNDPREV = 3;
    public const uint WM_WTSSESSION_CHANGE = 0x2B1, WM_POWERBROADCAST = 0x218;
    public const long WTS_CONSOLE_CONNECT = 0x1, WTS_SESSION_UNLOCK = 0x8, PBT_APMRESUMEAUTOMATIC = 0x12;
    public const int NOTIFY_FOR_THIS_SESSION = 0;
    public const uint WDA_NONE = 0, WDA_EXCLUDEFROMCAPTURE = 0x11;
    public const uint WM_DWMCOLORIZATIONCOLORCHANGED = 0x320, WM_DPICHANGED = 0x2E0;
    public const int CC_RGBINIT = 0x1, CC_FULLOPEN = 0x2, CC_ANYCOLOR = 0x100;

    [StructLayout(LayoutKind.Sequential)]
    public struct CHOOSECOLOR
    {
        public int lStructSize;
        public IntPtr hwndOwner, hInstance;
        public int rgbResult;
        public IntPtr lpCustColors;
        public int Flags;
        public IntPtr lCustData, lpfnHook, lpTemplateName;
    }

    [DllImport("comdlg32.dll", EntryPoint = "ChooseColorW")] public static extern bool ChooseColor(ref CHOOSECOLOR cc);

    public delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEX
    {
        public int cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName, lpszClassName; public IntPtr hIconSm;
    }
    [StructLayout(LayoutKind.Sequential)] public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] public static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool PeekMessage(out MSG m, IntPtr h, uint min, uint max, uint remove);
    [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] public static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] public static extern uint MsgWaitForMultipleObjects(uint n, IntPtr handles, bool all, uint ms, uint mask);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern IntPtr LoadCursor(IntPtr inst, int id);
    [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, int flags);
    [DllImport("user32.dll")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int cy, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("wtsapi32.dll")] public static extern bool WTSRegisterSessionNotification(IntPtr h, int flags);
    [DllImport("wtsapi32.dll")] public static extern bool WTSUnRegisterSessionNotification(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr SetCapture(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool AppendMenu(IntPtr menu, uint flags, int id, string? text);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool AppendMenu(IntPtr menu, uint flags, IntPtr submenu, string? text);
    [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] public static extern UIntPtr SetTimer(IntPtr h, int id, uint ms, IntPtr proc);
    [DllImport("user32.dll")] public static extern bool KillTimer(IntPtr h, int id);
    [DllImport("user32.dll")] public static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr h, IntPtr rect);
    [DllImport("user32.dll")] public static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] public static extern uint GetDoubleClickTime();
    public const uint MB_OK = 0, MB_ICONINFORMATION = 0x40, MB_SETFOREGROUND = 0x10000;
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string? name);
    [DllImport("dwmapi.dll")] public static extern int DwmFlush();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, System.Text.StringBuilder text, int max);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    public delegate bool EnumWindowsProc(IntPtr h, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint attach, uint to, bool on);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    public const int SW_RESTORE = 9;
}
