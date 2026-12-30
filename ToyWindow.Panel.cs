using System.Numerics;
using SharpGen.Runtime;
using Vortice.Direct2D1;
using Vortice.DirectComposition;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// The panel: a small terminal-like sheet that shows material, as the speech bubble carries what the toy
/// says. The toy hands it out: it slides from under the shape to somewhere about it (the shape may cover some of
/// it, as a bubble may), a sheet of dark glass, prints its lines one by one and stays where it is. A quote from the notes
/// goes there, and gets a half-hearted word once there was time to read it (a bubble, to click on into the
/// chat). One of Claude's remarks first has its source put up (what the matter is, and a few lines of
/// it for the look of it); the toy looks at that, then says the remark in a bubble.
/// One at a time, it stands for as long as what was said about it can still be brought back by the cursor
/// coming onto the toy (<see cref="RecallBubble"/>), then slides back under the toy without a sound; at once
/// if the bubble is sent away. The cursor treats it as it does a bubble: resting on it keeps it up, a click
/// carries what it is about on in the chat, a right-click sends it away; but it breaks when it goes that way, and
/// a left-drag moves it. The toy coming back into it and the next panel break it too: a remark not yet said
/// then stays unsaid, one being said goes on. Sent away before its remark, the toy complains (<see cref="Complain"/>).
/// </summary>
internal sealed partial class ToyWindow
{
    private const double PanelSlide = 0.5, PanelFadeIn = 0.1;   // out from under the shape to its place, and back
    private const double BlinkPeriod = 0.7;             // the block at the end, only until the toy speaks: a still panel costs nothing
    private const double LinePrint = 0.14;              // seconds from one printed line to the next
    private const double LookBefore = 2.0, LookPerChar = 0.06;  // seconds it goes on looking at the printed panel before it speaks: time to read the title
    private const double ComplainGap = 60;              // seconds before a broken panel gets another complaint
    private double _complainedAt = double.NegativeInfinity;

    private Quote? _panel;
    private Quote? _panelRemark;                        // still to be said, once the panel is printed and looked at
    private bool _panelToyClear;                        // the toy has been off it since it came up or was moved: running into it breaks it
    private Quote? _panelGrab;                          // the panel the left button is held on
    private bool _panelDragged, _panelClickable;        // moved since the press / letting go unmoved is a click
    private double _panelHoldUntil;                     // kept up by the cursor until then
    private double _panelSentAt = double.NegativeInfinity;  // clicked away at
    private double _panelStart, _panelPrintFrom, _panelPrinted, _panelTalkAt;
    private double _panelLeaveAt;                       // started back under the shape; infinite until then
    private int _panelLines;                            // lines it prints in all
    private Vector2 _panelFrom;                         // where it slides out from, scene DIPs
    private Rect _panelRect;                            // scene DIPs, while shown

    /// <summary>Its panel is up, the remark on it still to come.</summary>
    private bool Reading => _panel != null && _panelRemark != null;

    /// <summary>It is saying something or about to: anything else it might say by itself waits. A panel left standing doesn't count.</summary>
    private bool Showing => _bubble != null || Reading;

    private Vector2 PanelCenter => new((float)(_panelRect.X + _panelRect.Width / 2), (float)(_panelRect.Y + _panelRect.Height / 2));

    /// <summary>
    /// Put <paramref name="q"/>'s panel up, breaking the one still standing; false if it couldn't be.
    /// </summary>
    private bool ShowPanel(Quote q, double t)
    {
        if (_gfx == null) return false;
        try { _gfx.HideBubble(); }
        catch (SharpGenException) { return false; }
        _bubble = null;
        _lastFaded = null;
        _claudeBubble = false;
        BreakPanel(PanelCenter, Vector2.Zero);
        Vector2 size;
        float titleEnd;
        try { (size, _panelLines, titleEnd) = _gfx.StartPanel(PanelText(q)); }
        catch (SharpGenException) { return false; }
        _panel = q;
        _panelRemark = q.Shown ? null : q;
        _panelToyClear = false;
        _panelHoldUntil = 0;
        _panelStart = t;
        _panelLeaveAt = double.PositiveInfinity;
        _panelPrintFrom = t + PanelSlide;
        _panelPrinted = _panelPrintFrom + _panelLines * LinePrint;
        _panelTalkAt = _panelPrinted + (q.Nod ? Math.Clamp(1.5 + 0.06 * q.Title!.Length, 2, 6) : LookBefore + LookPerChar * (q.Title ?? q.Text).Length);
        _panelRect = PanelPlacement(size, titleEnd);
        _panelFrom = _scene.ViewCenter;
        PlacePanel();
        _scene.Nudge(PanelCenter);
        // It looks as soon as the panel is there, and keeps looking until it has something to say.
        if (_panelRemark != null) _scene.LookToward(PanelCenter, _panelTalkAt - t + 0.3);
        return true;
    }

    private void PlacePanel()
    {
        try { _gfx?.PlacePanel(new Vector2(MathF.Round((float)_panelRect.X * _scale - 1), MathF.Round((float)_panelRect.Y * _scale - 1))); }
        catch (SharpGenException) { }
    }

    /// <summary>Break the panel, if one is up, hit at <paramref name="at"/> by something moving at <paramref name="push"/>.</summary>
    private void BreakPanel(Vector2 at, Vector2 push, bool sound = true)
    {
        if (_panel == null) return;
        try { _gfx?.HidePanel(); }
        catch (SharpGenException) { }
        if (_panelLeaveAt == double.PositiveInfinity) _scene.BreakSheet(_panelRect, at, push, sound);   // on its way back it is just gone
        if (Reading)                                    // still looking at it: no staring on at where it was
        {
            _scene.LookToward(PanelCenter, 0.8);
            if (_bubble == null) _bubbleGoneAt = _clock.Elapsed.TotalSeconds;
        }
        _panel = _panelRemark = null;
        _scene.Sheet = null;
    }

    /// <summary>On the panel while it stands: not on its way out or back.</summary>
    private bool PanelHit(Vector2 p) =>
        _panel != null && _panelLeaveAt == double.PositiveInfinity && _clock.Elapsed.TotalSeconds >= _panelStart + PanelSlide && Within(_panelRect, p);

    /// <summary>It was just clicked away: a second click must not fall through to the window below.</summary>
    private bool PanelJustSent => _clock.Elapsed.TotalSeconds < _panelSentAt + FadeOut;

    /// <summary>Left button down on the panel. The second press of a double-click can only move it (<paramref name="click"/> false).</summary>
    private void OnPanelDown(Vector2 p, bool click)
    {
        GlassSfx.KeepWarm();                            // it may break next
        _panelGrab = _panel;
        _panelDragged = false;
        _panelClickable = click;
        _pressed = true;
        _downPos = p;
        _grabOffset = new Vector2((float)_panelRect.X, (float)_panelRect.Y) - p;
        SetCapture(_hwnd);
    }

    private void OnPanelMove(Vector2 p)
    {
        if (_panel == null || _panel != _panelGrab) return;     // gone under the cursor
        if (!_panelDragged && Vector2.Distance(p, _downPos) <= DragThreshold) return;
        _panelDragged = true;
        _panelToyClear = false;                         // put down on the toy, it doesn't break
        var at = p + _grabOffset;
        _panelRect = _panelRect with { X = at.X, Y = at.Y };
        PlacePanel();
        double t = _clock.Elapsed.TotalSeconds;
        if (Reading && t < _panelTalkAt) _scene.LookToward(PanelCenter, _panelTalkAt - t + 0.3);    // its eyes go along
    }

    private void OnPanelUp(Vector2 p)
    {
        bool click = _panelClickable && !_panelDragged && _panel != null && _panel == _panelGrab;
        _panelGrab = null;
        _pressed = false;
        ReleaseCapture();
        if (click) ClickPanel(p, _clock.Elapsed.TotalSeconds);
    }

    /// <summary>A click: on into the chat with what it is about, as from its bubble (which goes too), else just away.</summary>
    private void ClickPanel(Vector2 p, double t)
    {
        if (_panel is not { } q) return;
        if (!CanChatAbout(q)) { SendPanelAway(p, t); return; }
        var unsaid = _panelRemark;
        if (!TakeToChat(q, t))                          // Claude is busy: it stays, and what it was about to say comes after the notice
        {
            if (unsaid == null || _panel != q) return;
            _panelRemark = unsaid;
            _panelTalkAt = Math.Max(_panelTalkAt, _bubbleEnd + 1);
            return;
        }
        if (_bubble == q) DismissBubble(t);
        SendPanelAway(p, t, complain: false);
    }

    /// <summary>Clicked away at <paramref name="p"/>: it breaks there.</summary>
    private void SendPanelAway(Vector2 p, double t, bool complain = true)
    {
        var unsaid = _panelRemark;
        BreakPanel(p, Vector2.Zero);
        _panelSentAt = t;
        if (complain && unsaid != null) Complain(unsaid, t);
    }

    /// <summary>
    /// The user sent the panel away before <paramref name="unsaid"/> was said: a short complaint, which says it
    /// after all when clicked (<see cref="ClickBubble"/>). Not again within <see cref="ComplainGap"/>, so a
    /// few panels sent away in a row don't get a complaint each.
    /// </summary>
    private void Complain(Quote unsaid, double t)
    {
        if (t - _complainedAt < ComplainGap || _bubble != null || _scene.State != ToyState.Intact) return;
        if (_lines.Cutoff() is not { } line) return;
        if (ShowBubble(new Quote(line, unsaid.Source, Unsaid: unsaid, Face: "Cross"), t)) _complainedAt = t;
    }

    /// <summary>The monitors changed and the scene moved by <paramref name="shift"/>: the panel stays where it is on the real screen, or goes with its monitor.</summary>
    private void ShiftPanel(Vector2 shift)
    {
        if (_panel == null) return;
        _panelRect = _panelRect with { X = _panelRect.X + shift.X, Y = _panelRect.Y + shift.Y };
        _panelFrom += shift;
        if (_scene.Field is { } field && !field.Areas.Any(a => Within(a, PanelCenter)))
        {
            try { _gfx?.HidePanel(); }
            catch (SharpGenException) { }
            _panel = _panelRemark = null;
            _scene.Sheet = null;
            return;
        }
        PlacePanel();
    }

    /// <summary>What goes with the panel is still to be said, being said, or can be brought back: until then it stands.</summary>
    private bool PanelHeld(double t) =>
        t < _panelHoldUntil ||                          // the cursor is on it, or was a moment ago
        _panelRemark != null ||
        _bubble != null && _bubble == _panel && !_bubbleClosing ||
        _lastFaded is { } last && last.q == _panel && t - _bubbleGoneAt <= RecallWindow ||
        _panel!.Shown && t < _panelTalkAt + RecallWindow;   // a quote with nothing said about it: time to read it

    /// <summary>Every frame while it stands: print, have the remark said, break when the toy runs into it, go back when done with. True while it is changing.</summary>
    private bool UpdatePanel(double t)
    {
        _scene.Sheet = _panel != null ? _panelRect : null;
        if (_panel == null || _gfx == null) return false;
        if (Reading && (_scene.State != ToyState.Intact || _scene.Dragging)) DismissBubble(t);

        if (_panelLeaveAt < double.PositiveInfinity) return LeavePanel(t);

        // The shape and the bubble lie over it: on those the cursor isn't on the panel.
        if (_panelGrab != null || _scene.Cursor is { } c && PanelHit(c) && !_scene.HitTest(c) && !BubbleHit(c)) _panelHoldUntil = t + HoverGrace;

        // The toy breaks it only by coming back into it, well over its edge: it may come up right behind or beside the toy.
        float off = ToyScene.Distance(_panelRect, _scene.P);
        if (off > 1.3f * _scene.BodyRadius) _panelToyClear = true;
        else if (_panelToyClear && off < 0.5f * _scene.BodyRadius && _scene.State == ToyState.Intact)
        {
            BreakPanel(_scene.P, _scene.Vel);
            return false;
        }

        if (_panelRemark is { } q && t >= _panelTalkAt)
        {
            _panelRemark = null;
            ShowBubble(q, t);
        }
        // Out all the way first, and only to a shape that is whole.
        if (!PanelHeld(t) && t >= _panelStart + PanelSlide && _scene.State == ToyState.Intact) _panelLeaveAt = t;

        float alpha = (float)Math.Clamp((t - _panelStart) / PanelFadeIn, 0, 1);
        int lines = t >= _panelPrinted ? _panelLines
                  : t < _panelPrintFrom ? 0
                  : Math.Min((int)((t - _panelPrintFrom) / LinePrint) + 1, _panelLines);
        // It blinks a few times before the toy speaks, then stays lit.
        bool block = _panelRemark == null || t < _panelPrinted || (t - _panelPrinted) % BlinkPeriod < BlinkPeriod / 2;
        float slid = 1 - MathF.Pow(1 - (float)Math.Clamp((t - _panelStart) / PanelSlide, 0, 1), 3);
        try
        {
            _gfx.SlidePanel((_panelFrom - PanelCenter) * (1 - slid), 0.12f + 0.88f * slid);
            _gfx.DrawPanel(lines, block, alpha);
        }
        catch (SharpGenException) { }
        _layerMoving |= slid < 1 || _panelGrab != null && _panelDragged;
        return t < _panelPrinted || slid < 1 || _panelRemark != null || _panelLeaveAt < double.PositiveInfinity;
    }

    /// <summary>
    /// On its way back: the way it came, in reverse, to wherever the shape is by now. Nothing breaks it any
    /// more. True: it is moving.
    /// </summary>
    private bool LeavePanel(double t)
    {
        float p = (float)Math.Clamp((t - _panelLeaveAt) / PanelSlide, 0, 1), left = 1 - p * MathF.Sqrt(p);    // gathers speed, but is off at once
        try
        {
            if (p < 1)
            {
                _layerMoving = true;
                _gfx!.SlidePanel((_scene.ViewCenter - PanelCenter) * (1 - left), 0.12f + 0.88f * left);
                _gfx.FadePanel((float)Math.Clamp((1 - p) * PanelSlide / PanelFadeIn, 0, 1));
                return true;
            }
            _gfx!.HidePanel();
        }
        catch (SharpGenException) { }
        _scene.Nudge(PanelCenter);
        _panel = null;
        _scene.Sheet = null;
        return true;
    }

    /// <summary>
    /// Where the panel goes (scene DIPs): anywhere about the shape, from just beside it to right behind it, in
    /// its monitor. Of a number of places drawn by lot, the first where the shape is off the lines that matter
    /// (down to <paramref name="titleEnd"/>) and the panel off the cursor; failing that, the last one.
    /// </summary>
    private Rect PanelPlacement(Vector2 size, float titleEnd)
    {
        var c = _scene.ViewCenter;
        var area = _scene.Field!.Areas[_scene.Field.AreaFor(c)];
        double w = size.X, h = size.Y, r = ToyScene.Edge * _scene.Size * 0.8;
        Rect box = default;
        for (int i = 0; i < 30; i++)
        {
            // Far enough out to clear the shape on any side, so below it comes up as often as above.
            double x = c.X - w / 2 + (Random.Shared.NextDouble() * 2 - 1) * (w / 2 + 1.6 * r);
            double y = c.Y - h / 2 + (Random.Shared.NextDouble() * 2 - 1) * (h / 2 + 1.6 * r);
            box = new Rect(Math.Max(area.Left + 4, Math.Min(x, area.Right - 4 - w)), Math.Max(area.Top + 4, Math.Min(y, area.Bottom - 4 - h)), w, h);
            bool onTitle = Within(new Rect(box.X - 0.6 * r, box.Y - 0.6 * r, w + 1.2 * r, titleEnd + 1.2 * r), c);
            bool onCursor = _scene.Cursor is { } cur && Within(new Rect(box.X - 20, box.Y - 20, w + 40, h + 40), cur);
            if (!onTitle && !onCursor) break;
        }
        return box;
    }

#if DEBUG
    private double _demoAt = 4;
    private int _demoCount;

    /// <summary>Debug aid: with DS_PANEL set, made-up remarks come one after another, two on each matter, and nothing else is said.</summary>
    private bool PanelDemo(double t)
    {
        if (Environment.GetEnvironmentVariable("DS_PANEL") is not { Length: > 0 }) return false;
        if (Showing || _panel != null || t < _demoAt || !_scene.AtRest) return true;
        int i = _demoCount++, matter = i / 2 % 2;
        string title = matter == 0 ? "風扇在開機後全速轉了三分鐘" : "把面板做得像一塊玻璃";
        var lines = Enumerable.Range(1 + 4 * (i % 2), 9).Select(n => $"第 {n} 行 sample text for the look of it");
        ShowPanel(new Quote(i % 2 == 0 ? "這件事後來怎麼樣了？" : "再看一次，還是覺得有點怪。", "demo", new DateTime(2026, 1, 1 + matter), Key: "demo" + i,
                            Title: title, Excerpt: string.Join("\n", lines)), t);
        Log.Write($"panel demo {i}: {_panelRect.X:0},{_panelRect.Y:0} {_panelRect.Width:0}x{_panelRect.Height:0}, shape {_scene.P.X:0},{_scene.P.Y:0}, scale {_scale}");
        _demoAt = t + 14;
        return true;
    }

    private static readonly (string Look, string Line)[] FaceLines =
    {
        ("Flat", "所以又是線沒插好？"),
        ("Cross", "我還在看欸。"),
        ("Sorry", "查了三天，辛苦了。"),
        ("Pleased", "終於修好了。"),
        ("Doubt", "真的是這個原因嗎？"),
        ("Peer", "這個數字怪怪的。"),
        ("Wink", "這次一定會過。"),
    };

    /// <summary>Debug aid: with DS_FACES set, a line with each look comes in turn, over and over, and nothing else is said.</summary>
    private bool FaceDemo(double t)
    {
        if (Environment.GetEnvironmentVariable("DS_FACES") is not { Length: > 0 }) return false;
        if (Showing || t < _demoAt || !_scene.AtRest) return true;
        int i = _demoCount++ % FaceLines.Length;
        var (look, line) = FaceLines[i];
        if (!ShowBubble(new Quote(line, $"{i + 1}/{FaceLines.Length} {look}", Face: look), t)) return true;
        Log.Write($"face demo {i + 1}: {look}");
        _demoAt = t + 1;
        return true;
    }
#endif

    private enum PanelInk { Prompt, Main, Dim }

    /// <summary>
    /// What the panel prints: where it is from, as a command; then a quote as it is, or for a remark what the
    /// matter is and a few lines of the source.
    /// </summary>
    private static List<(string text, PanelInk ink)> PanelText(Quote q)
    {
        // Debug reports are all named the same: those go by their folder.
        string from = q.Note is not { } n ? $"{q.Source} · {q.Edited:MM-dd HH:mm}"
                    : Path.GetFileNameWithoutExtension(n).ToLowerInvariant() is "debug_report" or "report" or "readme" or "notes" or "index" &&
                      Path.GetFileName(Path.GetDirectoryName(n)) is { Length: > 0 } folder ? folder : Path.GetFileName(n);
        var lines = new List<(string, PanelInk)> { ("> " + RemarkSource.Cut(from, 21), PanelInk.Prompt), (q.Title ?? q.Text, PanelInk.Main) };
        if (q.Excerpt is { } e) lines.AddRange(e.Split('\n').Select(l => (l, PanelInk.Dim)));
        return lines;
    }

    private sealed partial class Graphics
    {
        private const float PanelPadX = 11, PanelPadY = 9, PanelLine = 18.5f, PanelMinWidth = 168, PanelMaxWidth = 320, PanelRatio = 0.75f;   // 4:3, like a terminal
        private const float PanelDepth = 4;             // the glass's thickness, on the right and below
        private IDCompositionVisual? _panelVisual;
        private IDCompositionEffectGroup? _panelFade;
        private Surface? _panelSurface;
        private IDWriteTextLayout? _panelLayout;
        private readonly List<ID2D1SolidColorBrush> _panelBrushes = new();
        private List<(uint start, uint length, int ink)> _panelRuns = new();    // what each printed line reveals
        private float[] _panelTops = Array.Empty<float>();          // each printed line's top, then the end
        private Vector2 _panelSize;                     // its front, without the thickness
        private (int lines, bool block) _panelDrawn;    // showing
        private float _panelAlpha, _panelScale;

        /// <summary>
        /// Right under the shape, made first, so the husks (each put right under the shape as it comes) lie over it.
        /// </summary>
        private void AddPanelVisual()
        {
            _comp.CreateVisual(out _panelVisual).CheckError();
            _comp.CreateEffectGroup(out _panelFade).CheckError();
            _panelVisual!.SetEffect(_panelFade);
            _root.AddVisual(_panelVisual, false, _visual);
        }

        /// <summary>
        /// Lay the panel out and make its surface, all of it still hidden. As narrow as holds the quote or title
        /// at a height of 3/4 its width, half of that left for an excerpt if there is one; what doesn't fit of
        /// the excerpt is left out, with room kept for the block on a line of its own. Its size in
        /// DIPs, how many lines it prints, and where the title ends.
        /// </summary>
        public (Vector2 size, int lines, float titleEnd) StartPanel(List<(string text, PanelInk ink)> text)
        {
            HidePanel();
            _dwrite ??= DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);
            string locale = System.Globalization.CultureInfo.CurrentUICulture.Name;
            using var format = _dwrite.CreateTextFormat("Consolas", null, FontWeight.Normal, FontStyle.Normal, FontStretch.Normal, 10.5f, locale);
            format.WordWrapping = WordWrapping.Wrap;
            format.SetLineSpacing(LineSpacingMethod.Uniform, PanelLine, PanelLine * 0.74f);
            string all = string.Join("\n", text.Select(l => l.text));
            _panelLayout = _dwrite.CreateTextLayout(all, format, PanelMaxWidth, 1000);

            _panelBrushes.Add(_renderer.NewBrush(new Rgb(132, 190, 146), 0.9f));      // in PanelInk's order
            _panelBrushes.Add(_renderer.NewBrush(new Rgb(232, 236, 242), 1));
            _panelBrushes.Add(_renderer.NewBrush(new Rgb(160, 168, 180), 0.6f));
            _panelBrushes.Add(_renderer.NewBrush(new Rgb(0, 0, 0), 0));
            _panelLayout.SetDrawingEffect(_panelBrushes[^1], new TextRange(0, (uint)all.Length));
            var inks = new List<(int end, PanelInk ink)>();
            int at = 0, mainEnd = text.Where(l => l.ink != PanelInk.Dim).Sum(l => l.text.Length + 1);
            foreach (var (line, ink) in text)
            {
                if (ink == PanelInk.Main) _panelLayout.SetFontSize(12.5f, new TextRange((uint)at, (uint)line.Length));
                at += line.Length + 1;
                inks.Add((at, ink));
            }

            // As laid out: a long line wraps, and prints as the several it became.
            float share = mainEnd < all.Length ? 0.5f : 1, width = PanelMinWidth, main;
            LineMetrics[] metrics;
            while (true)
            {
                _panelLayout.MaxWidth = width - 2 * PanelPadX;
                metrics = _panelLayout.LineMetrics;
                main = 0;
                uint n = 0;
                foreach (var l in metrics)
                {
                    if (n >= mainEnd) break;
                    main += l.Height;
                    n += l.Length;
                }
                if (main <= share * (width * PanelRatio - 2 * PanelPadY) || width >= PanelMaxWidth) break;
                width += 8;
            }
            _panelSize = new Vector2(width, MathF.Ceiling(MathF.Max(width * PanelRatio, main + PanelLine + 2 * PanelPadY)));
            _panelRuns = new();
            _panelTops = new float[metrics.Length + 1];
            uint start = 0;
            for (int i = 0; i < metrics.Length; i++)
            {
                if (_panelTops[i] + metrics[i].Height + PanelLine > _panelSize.Y - 2 * PanelPadY + 0.5f) break;
                var ink = inks.First(k => start < k.end || k.end > all.Length).ink;
                _panelRuns.Add((start, metrics[i].Length, (int)ink));
                start += metrics[i].Length;
                _panelTops[i + 1] = _panelTops[i] + metrics[i].Height;
            }
            _panelDrawn = (-1, false);
            var size = _panelSize + new Vector2(PanelDepth);
            _panelSurface = CreateSurface((int)MathF.Ceiling(size.X * _scale), (int)MathF.Ceiling(size.Y * _scale));
            _panelVisual!.SetContent(_panelSurface.Swap);
            _panelAlpha = _panelScale = -1;
            _panelFade!.SetOpacity(0);
            _uncommitted = true;
            return (size, _panelRuns.Count, PanelPadY + main);
        }

        /// <summary>The panel's top-left, window client pixels: set as it comes up, and while dragged.</summary>
        public void PlacePanel(Vector2 offset)
        {
            _panelVisual!.SetOffsetX(offset.X);
            _panelVisual.SetOffsetY(offset.Y);
            _uncommitted = true;
        }

        /// <summary>On its way: <paramref name="off"/> (DIPs) from its place, about its middle, at <paramref name="scale"/>. The layer moves; nothing is drawn.</summary>
        public void SlidePanel(Vector2 off, float scale)
        {
            if (_panelSurface == null || _panelScale == scale) return;
            _panelScale = scale;
            var m = Matrix3x2.CreateScale(scale, new Vector2(_panelSurface.Width, _panelSurface.Height) / 2) * Matrix3x2.CreateTranslation(off * _scale);
            _panelVisual!.SetTransform(ref m);
            _uncommitted = true;
        }

        /// <summary>
        /// Show the first <paramref name="lines"/> lines, with a <paramref name="block"/> where the next would
        /// print. Drawn again only when those change; fading is the layer's.
        /// </summary>
        public void DrawPanel(int lines, bool block, float alpha)
        {
            if (_panelSurface == null || _panelLayout == null) return;
            if (_panelDrawn != (lines, block))
            {
                for (int i = Math.Max(0, _panelDrawn.lines); i < lines; i++)
                    _panelLayout.SetDrawingEffect(_panelBrushes[_panelRuns[i].ink], new TextRange(_panelRuns[i].start, _panelRuns[i].length));
                _panelDrawn = (lines, block);
                _dc.Target = _panelSurface.Bitmap;
                _dc.BeginDraw();
                _dc.Clear(new Color4(0, 0, 0, 0));
                _dc.Transform = Matrix3x2.Identity;
                _renderer.Opacity = 1;
                _renderer.Sheet(new DeskShardling.Rect(0.5, 0.5, _panelSize.X + PanelDepth - 1, _panelSize.Y + PanelDepth - 1), PanelDepth);
                _renderer.Text(_panelLayout, new Vector2(PanelPadX, PanelPadY), new Rgb(232, 236, 242), 1);
                if (block)
                    _renderer.Card(new DeskShardling.Rect(PanelPadX, PanelPadY + _panelTops[lines] + 5, 5, 9), new Rgb(132, 190, 146), 0.9f, new Rgb(132, 190, 146), 0);
                _dc.EndDraw().CheckError();
                _dc.Target = null;
                _panelSurface.Swap.Present(1, PresentFlags.None).CheckError();
            }
            FadePanel(alpha);
        }

        public void FadePanel(float alpha)
        {
            if (_panelSurface == null || _panelAlpha == alpha) return;
            _panelAlpha = alpha;
            _panelFade!.SetOpacity(alpha);
            _uncommitted = true;
        }

        public void HidePanel()
        {
            if (_panelSurface == null) return;
            _panelVisual!.SetContent(null);
            _comp.Commit();
            _panelSurface.Dispose();
            _panelSurface = null;
            _panelLayout?.Dispose(); _panelLayout = null;
            foreach (var b in _panelBrushes) b.Dispose();
            _panelBrushes.Clear();
        }

        private void DisposePanel()
        {
            HidePanel();
            _panelFade?.Dispose();
            _panelVisual?.Dispose();
        }
    }
}
