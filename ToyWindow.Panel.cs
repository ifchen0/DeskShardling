using System.Numerics;
using SharpGen.Runtime;
using Vortice.Direct2D1;
using Vortice.DirectComposition;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace DeskShardling;

/// <summary>
/// The panel: a small terminal-like sheet that shows material, as the speech bubble carries what the toy
/// says. It is a thing of its own: it comes up somewhere about the shape, under it (which may cover some of
/// it, as a bubble may), prints its lines one by one and stays where it is. A quote from the notes
/// goes there, and gets a half-hearted word once there was time to read it (a bubble, to click on into the
/// chat). One of Claude's remarks first has its source put up (what the matter is, and a few lines of
/// it for the look of it); the toy looks at that, then says the remark in a bubble, and the two go together.
/// Clicks pass through it. The cursor coming onto it breaks it like a husk, so it is never in the way for
/// long: a remark not yet said then stays unsaid, one being said goes on.
/// </summary>
internal sealed partial class ToyWindow
{
    private const double PanelFadeIn = 0.2;
    private const double LinePrint = 0.14;              // seconds from one printed line to the next
    private const double LookBefore = 2.0, LookPerChar = 0.06;  // seconds it goes on looking at the printed panel before it speaks: time to read the title

    private Quote? _panel;
    private Quote? _panelRemark;                        // still to be said, once the panel is printed and looked at
    private bool _panelRecalled;                        // brought back: all of it at once
    private Quote? _brokenPanel;                        // whose panel was broken: brought back, only its bubble is
    private bool _panelClosing;
    private bool _panelClear;                           // the cursor has been off it since it came up: a touch breaks it
    private double _panelStart, _panelPrinted, _panelTalkAt, _panelEnd;
    private int _panelLines;
    private Rect _panelRect;                            // scene DIPs, while shown

    /// <summary>A panel or a bubble is up: anything else it might say by itself waits.</summary>
    private bool Showing => _bubble != null || _panel != null;

    /// <summary>Put <paramref name="q"/>'s panel up, in place of whatever is up; false if it couldn't be.</summary>
    private bool ShowPanel(Quote q, double t, bool recalled)
    {
        if (_gfx == null) return false;
        Vector2 size;
        float titleEnd;
        try
        {
            _gfx.HideBubble();
            _bubble = null;
            (size, _panelLines, titleEnd) = _gfx.StartPanel(PanelText(q));
        }
        catch (SharpGenException) { _panel = null; return false; }
        _lastFaded = null;
        _claudeBubble = false;
        _panel = q;
        _brokenPanel = null;
        _panelRemark = q.Shown ? null : q;
        _panelRecalled = recalled;
        _panelClosing = false;
        _panelClear = false;
        _panelStart = t;
        _panelPrinted = recalled ? t : t + PanelFadeIn + _panelLines * LinePrint;
        _panelTalkAt = recalled ? t : _panelPrinted + (q.Nod ? Math.Clamp(1.5 + 0.06 * q.Title!.Length, 2, 6) : LookBefore + LookPerChar * (q.Title?.Length ?? 0));
        _panelEnd = _panelRemark != null ? double.PositiveInfinity : _panelPrinted + Math.Clamp(3 + 0.1 * q.Text.Length, 4, 12);
        _panelRect = PanelPlacement(size, titleEnd);
        try { _gfx.PlacePanel(new Vector2(MathF.Round((float)_panelRect.X * _scale - 1), MathF.Round((float)_panelRect.Y * _scale - 1))); }
        catch (SharpGenException) { }
        // It looks as soon as the panel is there, and keeps looking until it has something to say.
        if (_panelRemark != null && !recalled)
            _scene.LookToward(new Vector2((float)(_panelRect.X + _panelRect.Width / 2), (float)(_panelRect.Y + _panelRect.Height / 2)),
                              _panelTalkAt - t + 0.3);
        return true;
    }

    /// <summary>Every frame while shown: print, have the remark said, go with its bubble. True while it is changing.</summary>
    private bool UpdatePanel(double t)
    {
        if (_panel == null || _gfx == null) return false;
        if (_scene.State != ToyState.Intact || _scene.Dragging) DismissBubble(t);

        bool onIt = _scene.Cursor is { } c && Within(_panelRect, c) && !_scene.HitTest(c) && !(_bubble != null && Within(_bubbleRect, c));
        if (!onIt) _panelClear = true;
        else if (_panelClear && !_panelClosing)
        {
            _gfx.HidePanel();
            _scene.BreakSheet(_panelRect, _scene.Cursor!.Value);
            if (_panelRemark != null)                   // still looking at it: no staring on at where it was
                _scene.LookToward(new Vector2((float)(_panelRect.X + _panelRect.Width / 2), (float)(_panelRect.Y + _panelRect.Height / 2)), 0.8);
            _brokenPanel = _panel;
            _panel = null;
            _panelRemark = null;
            if (_bubble == null) _bubbleGoneAt = t;
            return false;
        }

        if (_panelRemark is { } q && t >= _panelTalkAt)
        {
            _panelRemark = null;
            ShowBubble(q, t, _panelRecalled);
        }
        else if (_panelRemark == null)
        {
            if (_panel.Shown)
            {
                if (!_panelClosing && (onIt || ShapeHovered())) _panelEnd = Math.Max(_panelEnd, t + HoverGrace);
            }
            else if (!_panelClosing) _panelEnd = ReferenceEquals(_bubble, _panel) ? _bubbleEnd : Math.Min(_panelEnd, t);   // the two go together
        }

        float alpha = (float)Math.Clamp((t - _panelStart) / PanelFadeIn, 0, 1);
        if (t >= _panelEnd)
        {
            float f = (float)((t - _panelEnd) / FadeOut);
            if (f >= 1)
            {
                _gfx.HidePanel();
                if (_panel.Shown)
                {
                    _lastFaded = _panelClosing ? null : (_panel, false);
                    _bubbleGoneAt = t;
                }
                _panel = null;
                return false;
            }
            alpha *= 1 - f;
        }
        int lines = t >= _panelPrinted ? _panelLines : Math.Clamp((int)((t - _panelStart - PanelFadeIn) / LinePrint) + 1, 0, _panelLines);
        try { _gfx.DrawPanel(lines, alpha); }
        catch (SharpGenException) { }
        return t < _panelPrinted || alpha < 1 || _panelRemark != null || t >= _panelEnd;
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
        private IDCompositionVisual? _panelVisual;
        private IDCompositionEffectGroup? _panelFade;
        private Surface? _panelSurface;
        private IDWriteTextLayout? _panelLayout;
        private readonly List<ID2D1SolidColorBrush> _panelBrushes = new();
        private List<(uint start, uint length, int ink)> _panelRuns = new();    // what each printed line reveals
        private float[] _panelTops = Array.Empty<float>();          // each printed line's top, then the end
        private Vector2 _panelSize;
        private int _panelDrawn;                        // lines showing
        private float _panelAlpha;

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
        /// the excerpt is left out. Its size in DIPs, how many lines it prints, and where the title ends.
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
            _panelSize = new Vector2(width, MathF.Ceiling(MathF.Max(width * PanelRatio, main + 2 * PanelPadY)));
            _panelRuns = new();
            _panelTops = new float[metrics.Length + 1];
            uint start = 0;
            for (int i = 0; i < metrics.Length; i++)
            {
                if (_panelTops[i] + metrics[i].Height > _panelSize.Y - 2 * PanelPadY + 0.5f) break;
                _panelRuns.Add((start, metrics[i].Length, (int)inks.First(k => start < k.end || k.end > all.Length).ink));
                start += metrics[i].Length;
                _panelTops[i + 1] = _panelTops[i] + metrics[i].Height;
            }
            _panelSurface = CreateSurface((int)MathF.Ceiling(_panelSize.X * _scale), (int)MathF.Ceiling(_panelSize.Y * _scale));
            _panelDrawn = -1;
            _panelAlpha = -1;
            _panelFade!.SetOpacity(0);
            _panelVisual!.SetContent(_panelSurface.Swap);
            _uncommitted = true;
            return (_panelSize, _panelRuns.Count, PanelPadY + main);
        }

        /// <summary>The panel's top-left, window client pixels: set once, it stays there.</summary>
        public void PlacePanel(Vector2 offset)
        {
            _panelVisual!.SetOffsetX(offset.X);
            _panelVisual.SetOffsetY(offset.Y);
            _uncommitted = true;
        }

        /// <summary>
        /// Show the first <paramref name="lines"/> lines, with a block where the next would print, room
        /// permitting. Drawn again only when a line is added; fading is the layer's.
        /// </summary>
        public void DrawPanel(int lines, float alpha)
        {
            if (_panelSurface == null || _panelLayout == null) return;
            if (_panelDrawn != lines)
            {
                for (int i = Math.Max(0, _panelDrawn); i < lines; i++)
                    _panelLayout.SetDrawingEffect(_panelBrushes[_panelRuns[i].ink], new TextRange(_panelRuns[i].start, _panelRuns[i].length));
                _panelDrawn = lines;
                _dc.Target = _panelSurface.Bitmap;
                _dc.BeginDraw();
                _dc.Clear(new Color4(0, 0, 0, 0));
                _dc.Transform = Matrix3x2.Identity;
                _renderer.Opacity = 1;
                _renderer.Card(new DeskShardling.Rect(0.5, 0.5, _panelSize.X - 1, _panelSize.Y - 1), new Rgb(12, 14, 18), 0.88f, new Rgb(255, 255, 255), 0.24f);
                _renderer.Text(_panelLayout, new Vector2(PanelPadX, PanelPadY), new Rgb(232, 236, 242), 1);
                if (_panelTops[lines] + PanelLine <= _panelSize.Y - 2 * PanelPadY)
                    _renderer.Card(new DeskShardling.Rect(PanelPadX, PanelPadY + _panelTops[lines] + 5, 5, 9), new Rgb(132, 190, 146), 0.9f, new Rgb(132, 190, 146), 0);
                _dc.EndDraw().CheckError();
                _dc.Target = null;
                _panelSurface.Swap.Present(1, PresentFlags.None).CheckError();
            }
            if (_panelAlpha == alpha) return;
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
