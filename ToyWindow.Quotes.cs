using System.Diagnostics;
using System.IO;
using System.Numerics;
using SharpGen.Runtime;
using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// Quotes from the user's notes, shown now and then in a speech bubble above the shape.
/// Never while the user is typing, away, presenting or in Do Not Disturb, or while the shape is busy.
/// </summary>
internal sealed partial class ToyWindow
{
    private const double RareInterval = 30 * 60, OftenInterval = 10 * 60;   // seconds between quotes, on average
    private const double RetryLater = 60;               // not a good moment: look again in a minute
    private const double TypingPause = 5;               // seconds of no keystrokes before talking
    private const double PopTime = 0.3, FadeOut = 0.35;    // bubble pops out of the shape, then fades and shrinks
    private const double RevealRate = 28, MaxReveal = 2.5;  // typewriter: characters per second, longest reveal
    private const double HoverGrace = 1.5;              // seconds a bubble stays after the cursor leaves it
    private float BubbleGap => ToyScene.Edge * _scene.Size + 4;  // from the shape's center to the bubble's edge

    private Settings _settings = Settings.Load();
    private readonly NoteQuotes _quotes = new();
    private DateTime _settingsStamp;
    private double _lastSettingsCheck, _nextQuote = double.PositiveInfinity, _lastKeyAt = double.NegativeInfinity;

    private Quote? _bubble;
    private double _bubbleStart, _bubbleEnd;            // shown at / starts fading out at
    private double _bubbleGoneAt = double.NegativeInfinity;    // the last bubble finished fading out
    private double _revealStart, _revealEnd;            // typewriter span
    private int _bubbleLen;
    private bool _bubbleClosing;                        // clicked away (or the shape got busy): hovering no longer holds it
    private bool _bubbleThinking;                       // the dots while Claude picks: up until what was asked for replaces it
    private bool _bubbleSticky;                         // "your turn": up until the user is back (see KeepSticky)
    private string _stickyProject = "";
    private double _lastFrontCheck = double.NegativeInfinity;
    private bool _saidPickLast;                         // Say something last said a pick: a quote's turn next
    private const string ThinkingDots = "• • •";
    private const double ThinkingStep = 0.4;            // seconds per dot
    private Vector2 _bubbleSize;                         // DIPs
    private Rect _bubbleRect;                           // scene DIPs, while shown
    private (Vector2 px, float a, float s) _bubblePlaced = (new(float.NaN), -1, -1);

    private void InitQuotes()
    {
        _settingsStamp = SettingsStamp();
        _scene.SetSize((float)_settings.Size, instant: true);
        ApplySettings(_clock.Elapsed.TotalSeconds);
    }

    private static DateTime SettingsStamp() =>
        File.Exists(Settings.FilePath) ? File.GetLastWriteTimeUtc(Settings.FilePath) : DateTime.MinValue;

    private void ApplySettings(double t)
    {
        _quotes.SetSource(_settings.NotesFolder, _settings.Exclude);
        _scene.SetSize((float)_settings.Size);           // eases to an edited value
        ApplyWater();
        ScheduleQuote(t, first: true);
    }

    private void SaveSettings()
    {
        _settings.Save();
        _settingsStamp = SettingsStamp();
    }

    private void ScheduleQuote(double t, bool first = false)
    {
        double interval = _settings.Quotes switch
        {
            QuoteFrequency.Often => OftenInterval,
            QuoteFrequency.Rare => RareInterval,
            _ => double.PositiveInfinity,
        };
        // The first one comes a little sooner, so a new setting shows its effect.
        double f = first ? 0.2 + 0.2 * Random.Shared.NextDouble() : 0.7 + 0.6 * Random.Shared.NextDouble();
        _nextQuote = t + interval * f;
    }

    /// <summary>About once a second: pick up settings edits and notes changes, and talk when it's time.</summary>
    private void QuotesTick(double t)
    {
        if (t - _lastSettingsCheck > 5)
        {
            _lastSettingsCheck = t;
            var stamp = SettingsStamp();
            if (stamp != _settingsStamp)
            {
                _settingsStamp = stamp;
                _settings = Settings.Load();
                ApplySettings(t);
            }
        }
        _quotes.RescanIfStale();
        PicksTick(t);

        if (_bubble != null || t < _nextQuote) return;
        if (CanTalk(t) && _quotes.Next() is { } q)     // picks wait for the cursor (PicksNear)
        {
            ShowQuote(q, t);
            ScheduleQuote(t);
        }
        else _nextQuote = t + RetryLater;
    }

    /// <summary>
    /// Only when it won't interrupt: the user is here but not typing, nothing full-screen or quiet-hours,
    /// the shape idle and not passing on what Claude is doing.
    /// </summary>
    private bool CanTalk(double t) =>
        _scene.State == ToyState.Intact && !_scene.Dragging && !_pressed && !_scene.Dozing && !_scene.Relaying &&
        t - _lastKeyAt > TypingPause &&
        _lastInputTick != 0 && UserInput.SecondsSince(_lastInputTick) < 120 &&
        SHQueryUserNotificationState(out int state) == 0 && state == QUNS_ACCEPTS_NOTIFICATIONS;

    /// <summary>
    /// "Say something" from the menu. With quotes on, Claude's picks take turns with quotes from the notes,
    /// and a quote stands in, never a wait, while there is no pick (an empty stock is refilled in the
    /// background, once the gap since the last try is over). With quotes off there is nothing to stand in:
    /// a waiting pick, else Claude is asked and its first pick is said when it arrives, the dots showing
    /// meanwhile.
    /// </summary>
    private void SayNow(double t)
    {
        if (_settings.Quotes != QuoteFrequency.Off)
        {
            if (!_saidPickLast && SayPick(t)) { _saidPickLast = true; return; }
            if (PicksEnabled && !_picks.HasPending && !_picks.Asking && PickGapOver)
                _refillDue = true;
            if (_quotes.Next() is { } q && ShowQuote(q, t)) { _saidPickLast = false; return; }
            if (SayPick(t)) { _saidPickLast = true; return; }  // no quote to be had (still reading, say): a pick after all
            SayQuote(t);
            return;
        }
        if (SayPick(t)) return;
        if (PicksEnabled)
        {
            _picksManual = true;                        // say the first pick (or fall back) once it arrives
            if (!_picks.Asking) AskPicks();
            ShowThinking(t);
            return;
        }
        SayQuote(t);
    }

    /// <summary>A quote right away, or a hint about why there is none (<paramref name="claudeError"/> first, if given).</summary>
    private void SayQuote(double t, string? claudeError = null)
    {
        if (_settings.Quotes != QuoteFrequency.Off && _quotes.Next() is { } q)
        {
            ShowQuote(q, t);
            return;
        }
        string hint = claudeError != null ? $"Claude didn't pick anything ({claudeError})."
            : _settings.Quotes == QuoteFrequency.Off ? "Nothing to say right now."
            : _settings.NotesFolder == null ? "Nothing to say yet: right-click → Settings → Quotes → Notes folder…"
            : _quotes.Scanning ? "Still reading your notes…"
            : "Found nothing to quote in that folder (.md and .txt files).";
        ShowQuote(new Quote(hint, "DeskShardling"), t);
    }

    /// <summary>Put <paramref name="q"/> up in a bubble; false if it couldn't be shown (no graphics right now).</summary>
    private bool ShowQuote(Quote q, double t)
    {
        if (_gfx == null) return false;
        try { _bubbleSize = _gfx.StartBubble(q, _scene.WaterColor); }
        catch (SharpGenException) { return false; }
        _scene.Speak();                                 // a little hop as it starts talking
        _bubble = q;
        _bubbleClosing = false;
        _bubbleThinking = false;
        _bubbleSticky = false;
        _claudeBubble = false;
        _bubbleLen = q.Text.Length;
        _bubbleStart = t;
        _revealStart = t + PopTime * 0.6;
        _revealEnd = _revealStart + Math.Min(_bubbleLen / RevealRate, MaxReveal);
        // Then long enough to read: longer lines stay longer.
        _bubbleEnd = _revealEnd + Math.Clamp(3 + 0.1 * _bubbleLen, 4, 12);
        _bubblePlaced = (new(float.NaN), -1, -1);
        return true;
    }

    /// <summary>
    /// Dots that come one by one, over and over, while Claude picks what to say. They stay until the pick
    /// (or a quote, or why there is none) replaces them, or they are clicked away.
    /// </summary>
    private void ShowThinking(double t)
    {
        if (_bubbleThinking && _bubble != null && !_bubbleClosing) return;
        if (!ShowQuote(new Quote(ThinkingDots, "Claude"), t)) return;
        _bubbleThinking = true;
        _bubbleEnd = double.PositiveInfinity;
    }

    private void DismissBubble(double t)
    {
        if (_bubble == null) return;
        _bubbleEnd = Math.Min(_bubbleEnd, t);
        _bubbleClosing = true;
    }

    private bool BubbleHit(Vector2 p) =>
        _bubble != null && p.X >= _bubbleRect.Left && p.X <= _bubbleRect.Right && p.Y >= _bubbleRect.Top && p.Y <= _bubbleRect.Bottom;

    /// <summary>The cursor rests on a bubble that hasn't been sent away: being read, so it stays.</summary>
    private bool BubbleHovered() => !_bubbleClosing && _scene.Cursor is { } c && BubbleHit(c);

    /// <summary>Every frame while shown: follow the shape, fade in and out. True while it is still changing.</summary>
    private bool UpdateBubble(double t)
    {
        if (_bubble == null || _gfx == null) return false;
        if (_scene.State != ToyState.Intact || _scene.Dragging) DismissBubble(t);
        // Held while the cursor is on it (brought back if it had started to fade), then a moment more.
        if (BubbleHovered()) _bubbleEnd = Math.Max(_bubbleEnd, t + HoverGrace);
        if (_bubbleSticky) KeepSticky(t);

        float alpha, scale;
        if (t < _bubbleEnd)
        {
            float p = (float)Math.Clamp((t - _bubbleStart) / PopTime, 0, 1);
            alpha = MathF.Min(1, p * 1.5f);
            scale = 0.25f + 0.75f * EaseOutBack(p);
        }
        else
        {
            float q = (float)((t - _bubbleEnd) / FadeOut);
            if (q >= 1)
            {
                _gfx.HideBubble();
                _bubble = null;
                _bubbleGoneAt = t;
                return false;
            }
            alpha = 1 - q;
            scale = 1 - 0.35f * q * q;
        }

        var (rect, tailX, tailDown) = BubblePlacement();
        _bubbleRect = rect;
        int chars = t <= _revealStart ? 0
            : _bubbleThinking ? 2 * ((int)((t - _revealStart) / ThinkingStep) % 3) + 1    // 1, 2, 3 dots (with the spaces)
            : t >= _revealEnd ? _bubbleLen
            : (int)(_bubbleLen * (t - _revealStart) / (_revealEnd - _revealStart));
        try { _gfx.DrawBubble(chars, _bubbleThinking || t >= _revealEnd, tailX, tailDown); }
        catch (SharpGenException) { }

        // The surface holds the box plus the tail, above or below it; it scales about the tail's tip.
        float tail = Graphics.BubbleTail;
        var topLeft = new Vector2((float)rect.X, (float)rect.Y - (tailDown ? 0 : tail));
        var px = new Vector2(MathF.Round(topLeft.X * _scale - 1), MathF.Round(topLeft.Y * _scale - 1));
        var pivot = new Vector2(tailX, tailDown ? (float)rect.Height + tail : 0) * _scale;
        if ((px, alpha, scale) != _bubblePlaced)
        {
            _gfx.PlaceBubble(px, alpha, scale, pivot);
            _bubblePlaced = (px, alpha, scale);
        }
        return t < _revealEnd || alpha < 1 || scale != 1 || t >= _bubbleEnd;
    }

    /// <summary>
    /// A sticky bubble stays until the user is back: clicked away, read (the cursor rested on it; it then
    /// goes like any other once the cursor leaves), or the session's window brought to the front (looked
    /// for once a second).
    /// </summary>
    private void KeepSticky(double t)
    {
        bool read = _bubbleClosing || BubbleHovered();
        bool back = false;
        if (!read && t - _lastFrontCheck >= 1)
        {
            _lastFrontCheck = t;
            back = ClaudeInFront(_stickyProject);
        }
        if (!read && !back) return;
        _bubbleSticky = false;
        if (back) _bubbleEnd = t;
        else if (!_bubbleClosing) _bubbleEnd = t + HoverGrace;
    }

    /// <summary>Overshoot a little, then settle: 0 -> 1 with a springy pop.</summary>
    private static float EaseOutBack(float p)
    {
        const float c1 = 1.70158f, c3 = c1 + 1;
        float x = p - 1;
        return 1 + c3 * x * x * x + c1 * x * x;
    }

    /// <summary>
    /// The box (scene DIPs) above the shape with its tail pointing down at it, or below with the tail up
    /// near a monitor's top edge; kept inside the shape's monitor. Tail x is from the box's left.
    /// </summary>
    private (Rect box, float tailX, bool tailDown) BubblePlacement()
    {
        var c = _scene.ViewCenter;
        var area = _scene.Field!.Areas[_scene.Field.AreaFor(c)];
        double w = _bubbleSize.X, h = _bubbleSize.Y, tail = Graphics.BubbleTail;
        double x = Math.Max(area.Left + 4, Math.Min(c.X - w / 2, area.Right - 4 - w));
        double y = c.Y - BubbleGap - tail - h;
        bool down = true;
        if (y < area.Top + 4)
        {
            y = c.Y + BubbleGap + tail;
            down = false;
        }
        // Keep the tail clear of the rounded corners; half-DIP steps avoid redrawing for tiny moves.
        float tailX = MathF.Round(Math.Clamp((float)(c.X - x), 17, (float)w - 17) * 2) / 2;
        return (new Rect(x, y, w, h), tailX, down);
    }

    // ------------------------------------------------------------ menu

    private const int MenuExit = 2, MenuSay = 3, MenuFolder = 4, MenuSettings = 5, MenuHelp = 6, MenuClaude = 9, MenuFrequency = 10,
                      MenuQuotesToggle = 14;

    /// <summary>
    /// Settings → Quotes: an on tick (on when ticked), then what belongs to it, grayed while it is off:
    /// how often and the notes folder.
    /// </summary>
    private IntPtr QuotesMenu()
    {
        var menu = CreatePopupMenu();
        bool on = _settings.Quotes != QuoteFrequency.Off;
        AppendMenu(menu, MF_STRING | (on ? MF_CHECKED : 0), MenuQuotesToggle, "Quotes from my notes");
        uint off = on ? 0 : MF_GRAYED;
        var current = on ? _settings.Quotes : _settings.QuotesWhenOn;  // while off, the pace they come back at
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        (QuoteFrequency f, string label)[] options =
        {
            (QuoteFrequency.Rare, "Now and then (~30 min)"),
            (QuoteFrequency.Often, "Often (~10 min)"),
        };
        foreach (var (f, label) in options)
            AppendMenu(menu, MF_STRING | off | (current == f ? MF_CHECKED : 0), MenuFrequency + (int)f, label);
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        string folder = _settings.NotesFolder is { } d ? $" ({Path.GetFileName(d.TrimEnd('\\', '/'))})" : "";
        AppendMenu(menu, MF_STRING | off, MenuFolder, "Notes folder…" + folder);
        return menu;
    }

    /// <summary>Settings → Claude: Claude's picks (grayed without Claude Code's CLI), then Claude activity.</summary>
    private IntPtr ClaudeMenu()
    {
        var menu = CreatePopupMenu();
        AddPicksItems(menu);
        uint claude = !ClaudeHooks.Available ? MF_GRAYED : ClaudeHooks.InstalledPath() != null ? MF_CHECKED : 0;
        AppendMenu(menu, MF_STRING | claude, MenuClaude, "Show Claude activity");
        return menu;
    }

    /// <summary>
    /// Open the settings file in whatever handles .json; failing that (no association, or the file
    /// couldn't be written), Notepad; failing that, nothing. Runs inside the window procedure, where an
    /// unhandled exception would end the app.
    /// </summary>
    private static void OpenSettingsFile()
    {
        var path = Settings.FilePath;
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return;
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    /// <summary>Handle a quote menu command; false if it isn't one.</summary>
    private bool OnQuoteMenu(int cmd)
    {
        double t = _clock.Elapsed.TotalSeconds;
        switch (cmd)
        {
            case MenuSay:
                SayNow(t);
                return true;
            case MenuFolder:
                ForceClickThrough();                    // the dialog is modal: don't block the rest of the screen
                if (FolderPicker.Pick(_hwnd, "Choose a folder of notes to quote from", _settings.NotesFolder) is { } path)
                {
                    _settings.NotesFolder = path;
                    SaveSettings();
                    ApplySettings(t);
                }
                return true;
            case MenuClaude:
                ToggleClaudeHooks(t);
                return true;
            case MenuSettings:
                if (!File.Exists(Settings.FilePath)) SaveSettings();
                OpenSettingsFile();
                return true;
            case MenuQuotesToggle:
                if (_settings.Quotes != QuoteFrequency.Off)
                {
                    _settings.QuotesWhenOn = _settings.Quotes;
                    _settings.Quotes = QuoteFrequency.Off;
                }
                else _settings.Quotes = _settings.QuotesWhenOn;
                SaveSettings();
                SyncPicksNotes();                       // quotes off: Claude's picks no longer quote the notes either
                ScheduleQuote(t, first: true);
                return true;
            case >= MenuFrequency and < MenuFrequency + 3:
                _settings.Quotes = (QuoteFrequency)(cmd - MenuFrequency);
                SaveSettings();
                ScheduleQuote(t, first: true);
                return true;
        }
        return false;
    }
}
