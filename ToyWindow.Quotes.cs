using System.Diagnostics;
using System.Numerics;
using SharpGen.Runtime;
using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// Things to say in a speech bubble above the shape: the toy's own built-in lines (<see cref="LinePack"/>) and,
/// when the user lets it, quotes from their notes, about half and half. On request (Do something), or by
/// itself now and then when that is on; never by itself while the user is typing, away, presenting or in Do
/// Not Disturb, or while the shape is busy.
/// </summary>
internal sealed partial class ToyWindow
{
    private const double RareInterval = 30 * 60, OftenInterval = 10 * 60;   // seconds between quotes, on average
    private const double RetryLater = 60;               // not a good moment: look again in a minute
    private const double TypingPause = 5;               // seconds of no keystrokes before talking
    private const double PopTime = 0.3, FadeOut = 0.35;    // bubble pops out of the shape, then fades and shrinks
    private const double RevealRate = 28, MaxReveal = 2.5;  // typewriter: characters per second, longest reveal
    private const double HoverGrace = 1.5;              // seconds a bubble stays after the cursor leaves it
    private const double RecallWindow = 5;              // seconds after fading out that the cursor on the shape brings it back
    private float BubbleGap => ToyScene.Edge * _scene.Size + 4;  // from the shape's center to the bubble's edge

    private Settings _settings = Settings.Load();
    private readonly NoteQuotes _quotes = new();
    private readonly LinePack _lines = new();
    private const double NoteShare = 0.5;               // with notes quoted: how often a line comes from them
    private DateTime _settingsStamp;
    private double _lastSettingsCheck, _nextQuote = double.PositiveInfinity, _lastKeyAt = double.NegativeInfinity;

    private Quote? _bubble;
    private double _bubbleStart, _bubbleEnd;            // shown at / starts fading out at
    private double _bubbleGoneAt = double.NegativeInfinity;    // the last bubble finished fading out
    private double _revealStart, _revealEnd;            // typewriter span
    private int _bubbleLen;
    private bool _bubbleClosing;                        // clicked away (or the shape got busy): hovering no longer holds it
    private bool _bubbleSticky;                         // "your turn": up until the user is back (see KeepSticky)
    private string _stickyProject = "";
    private double _lastFrontCheck = double.NegativeInfinity;
    private Vector2 _bubbleSize;                         // DIPs
    private bool? _bubbleAbove;                         // the side of the shape it is on; null: not placed yet
    private Rect _bubbleRect;                           // scene DIPs, while shown
    private (Quote q, bool claude)? _lastFaded;          // the last bubble that faded out on its own, to bring back
    private Quote? _said;                               // the last line said, to say again when asked
    private bool _shapeWasHovered;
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
        _quotes.SetSource(_settings.UseNotes ? _settings.NotesFolder : null, _settings.Exclude);
        if ((float)_settings.Size != _scene.UserSize) _scene.SetSize((float)_settings.Size);   // eases to an edited value
        _scene.FitSize = _settings.FitSize;
        ApplyFigures();
        ApplyWater();
        _scene.StayOnScreen = _settings.StayOnScreen;
        GlassSfx.Enabled = _settings.Sounds;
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
#if DEBUG
        if (PanelDemo(t) || FaceDemo(t)) return;
#endif
        _quotes.RescanIfStale();
        PicksTick(t);

        if (Showing || t < _nextQuote) return;
        // Not straight after another bubble (a remark, Claude's activity, a notice): the same wait as for picks.
        if (CanTalk(t) && t - _bubbleGoneAt >= PickCooldown && NextLine() is { } q)   // picks wait for the cursor (PicksNear)
        {
            SayLine(q, t);
            ScheduleQuote(t);
        }
        else _nextQuote = t + RetryLater;
    }

    /// <summary>
    /// Only when it won't interrupt: the user is here but not typing, nothing full-screen or quiet-hours,
    /// the shape idle (no trick or trip under way) and not passing on what Claude is doing.
    /// </summary>
    private bool CanTalk(double t) =>
        _scene.AtRest && !_scene.Dragging && !_pressed && !_scene.Dozing && !_scene.Relaying &&
        t - _lastKeyAt > TypingPause &&
        _lastInputTick != 0 && UserInput.SecondsSince(_lastInputTick) < 120 &&
        SHQueryUserNotificationState(out int state) == 0 && state == QUNS_ACCEPTS_NOTIFICATIONS;

    private const double SpeakShare = 0.5;              // "Do something": how often that is saying something
    private ToyScene.Deed? _lastDeed;                   // the trick last asked for, unless it said something since

    /// <summary>"Do something" from the menu: say something or do a trick, about half and half.</summary>
    private void DoNow(double t)
    {
        if (HadEnough(t)) return;
        bool speak = Random.Shared.NextDouble() < SpeakShare || !_scene.TakesDeeds;
#if DEBUG
        if (Environment.GetEnvironmentVariable("DS_LINE") is { Length: > 0 }) speak = true;
        if (Environment.GetEnvironmentVariable("DS_ACT") is { Length: > 0 }) speak = false;
#endif
        if (speak) { SayNow(t); return; }
        var deed = ToyScene.PickDeed(_lastDeed, () => _scene.NextFigure?.Invoke() ?? FigureStore.Any());
        _scene.Perform(deed);
        _lastDeed = deed;
    }

    /// <summary>"Do that again": the last line, or the trick if one was asked for since. Its idle acts don't count, or the line would soon be out of reach.</summary>
    private void DoAgain(double t)
    {
        if (_lastDeed is not { } deed) SayAgain(t);
        else if (!HadEnough(t)) _scene.Perform(deed);
    }

    private const int MaxAsks = 5;                      // asked this often within the window, it refuses the next one
    private const double AskWindow = 60, SulkTime = 120;    // seconds
    private readonly Queue<double> _asks = new();
    private double _sulkUntil = double.NegativeInfinity;

    /// <summary>It refused a moment ago: the menu offers neither anything new nor the last again meanwhile.</summary>
    private bool Sulking => _clock.Elapsed.TotalSeconds < _sulkUntil;

    /// <summary>Counts a request; true if that was one too many in a short while: it says so, crossly, and turns away.</summary>
    private bool HadEnough(double t)
    {
        while (_asks.Count > 0 && t - _asks.Peek() > AskWindow) _asks.Dequeue();
        if (_asks.Count < MaxAsks) { _asks.Enqueue(t); return false; }
        if (_lines.Refusal() is not { } line || !ShowQuote(new Quote(line, "DeskShardling", Face: "Cross"), t)) return false;
        _scene.TurnAway(_bubbleEnd - t);
        _asks.Clear();
        _sulkUntil = t + SulkTime;
#if DEBUG
        // Debug aid: DS_SULK=<seconds> until it is over it.
        if (double.TryParse(Environment.GetEnvironmentVariable("DS_SULK"), out double sulk)) _sulkUntil = t + sulk;
#endif
        return true;
    }

    /// <summary>
    /// Say something now: Claude's next pick if one is waiting, else a line (<see cref="NextLine"/>),
    /// never a wait (an empty stock is refilled in the background, once the gap since the last try is
    /// over).
    /// </summary>
    private void SayNow(double t)
    {
#if DEBUG
        // Debug aid: with DS_LINE set (see LinePack.Next), go straight to the built-in line.
        if (Environment.GetEnvironmentVariable("DS_LINE") is { Length: > 0 }) { SayQuote(t); return; }
#endif
        if (SayPick(t)) return;
        if (PicksEnabled && !_picks.Asking && PickGapOver) _refillDue = true;
        SayQuote(t);
    }

    /// <summary>A line right away; a shrug only if even the built-in lines couldn't be read.</summary>
    private void SayQuote(double t)
    {
        if (NextLine() is { } q) SayLine(q, t);
        else ShowQuote(new Quote("Nothing to say right now.", "DeskShardling"), t);
    }

    /// <summary>
    /// Say a remark, a quote or a built-in line, and keep it for <see cref="SayAgain"/>, also if it gets cut
    /// short. Notices and Claude's activity go straight to <see cref="ShowQuote"/>: not worth a repeat.
    /// </summary>
    private bool SayLine(Quote q, double t)
    {
        if (q.Shown && _lines.Nod() is { } nod) q = q.With(nod);
        if (!ShowQuote(q, t)) return false;
        _said = q;
        _lastDeed = null;
        // Said about the weather, it leaves a picture of it where it stood: easy to miss otherwise. Broken by the cursor, that has it say the line again.
        if (q.Weather is { } w && FigureStore.ForWeather(w) is { } f) _scene.LeaveFigure(f, () => _retell = q);
        return true;
    }

    private Quote? _retell;                             // its picture was just broken: to be said again

    /// <summary>Every frame: say the line of a broken picture again, once it is free to; no new picture this time.</summary>
    private void Retell(double t)
    {
        if (_retell is not { } q || Showing || _pressed || _scene.Dragging || _scene.State != ToyState.Intact) return;
        _retell = null;
        if (!ShowQuote(q, t)) return;
        _said = q;
        _lastDeed = null;
    }

    /// <summary>The last line once more, with its panel if it had one.</summary>
    private void SayAgain(double t)
    {
        if (_said is not { } q) return;
        if (_panel != q || _panelLeaveAt < double.PositiveInfinity) ShowQuote(q, t);
        else if (!Reading && !q.Shown) ShowBubble(q, t);    // its panel still stands: only the words
    }

    /// <summary>A quote from the notes about half the time while they are quoted, else a built-in line.</summary>
    private Quote? NextLine()
    {
        bool notes = _settings.UseNotes && _quotes.Count > 0;
#if DEBUG
        if (Environment.GetEnvironmentVariable("DS_LINE") is { Length: > 0 }) notes = false;
#endif
        if (notes && Random.Shared.NextDouble() < NoteShare && _quotes.Next() is { } q) return q;
        if (_settings.CheckWeather) Weather.Refresh();
        if (_settings.CheckHealth) SystemHealth.Refresh();
        return _lines.Next(DateTime.Now) ??(notes ? _quotes.Next() : null);
    }

    /// <summary>
    /// Put <paramref name="q"/> up: in the panel when it is material or a remark on some, else in a bubble.
    /// False if it couldn't be shown (no graphics right now).
    /// </summary>
    private bool ShowQuote(Quote q, double t, bool quiet = false)
    {
        if (q.Shown || q.Title != null) return ShowPanel(q, t);
        _panelRemark = null;                            // this takes its turn; the panel stays
        return ShowBubble(q, t, quiet: quiet);
    }

    private bool ShowBubble(Quote q, double t, bool recalled = false, bool quiet = false)
    {
        if (_gfx == null) return false;
        try { _bubbleSize = _gfx.StartBubble(q, _scene.WaterColor); }
        catch (SharpGenException) { return false; }
        if (!recalled) _scene.Speak();                  // a little hop as it starts talking
        if (!recalled && !quiet) GlassSfx.Mutter(_scene.P.X);     // and a soft tap with it; Claude lines have their own chime
        _lastFaded = null;
        _bubble = q;
        _bubbleAbove = null;
        _bubbleClosing = false;
        _bubbleSticky = false;
        _claudeBubble = false;
        _bubbleLen = q.Text.Length;
        _bubbleStart = t;
        _revealStart = t + PopTime * 0.6;
        // Brought back: already read once, so all of it at once.
        _revealEnd = recalled ? _revealStart : _revealStart + Math.Min(_bubbleLen / RevealRate, MaxReveal);
        // Then long enough to read: longer lines stay longer.
        _bubbleEnd = _revealEnd + Math.Clamp(3 + 0.1 * _bubbleLen, 4, 12);
        _bubblePlaced = (new(float.NaN), -1, -1);
        if (!recalled) _scene.SpeakWith(q.Face, (float)(_bubbleEnd - t));
        return true;
    }

    /// <summary>Send away what it is saying, or about to say; a panel stays, as a husk would.</summary>
    private void DismissBubble(double t)
    {
        _panelRemark = null;
        if (_bubble == null) return;
        _panelHoldUntil = 0;                            // its panel goes with it, even if the cursor was just on that
        _bubbleEnd = Math.Min(_bubbleEnd, t);
        _bubbleClosing = true;
        _scene.EndLook();
    }

    private bool BubbleHit(Vector2 p) => _bubble != null && Within(_bubbleRect, p);

    private static bool Within(Rect r, Vector2 p) => p.X >= r.Left && p.X <= r.Right && p.Y >= r.Top && p.Y <= r.Bottom;

    /// <summary>The cursor rests on a bubble that hasn't been sent away: being read, so it stays.</summary>
    private bool BubbleHovered() => !_bubbleClosing && _scene.Cursor is { } c && BubbleHit(c);

    /// <summary>The cursor rests on the whole shape.</summary>
    private bool ShapeHovered() => _scene.State == ToyState.Intact && _scene.Cursor is { } c && _scene.HitTest(c);

    /// <summary>
    /// The cursor just came onto the shape a few seconds after a bubble faded out on its own: show that one
    /// again, as it was (no hop, no typewriter); its panel still stands, unless it was broken. Not one clicked
    /// away, nor while the shape can't talk.
    /// </summary>
    private void RecallBubble(double t)
    {
        bool hovered = ShapeHovered();
        bool entered = hovered && !_shapeWasHovered;
        _shapeWasHovered = hovered;
        if (!entered || Showing || _lastFaded is not { } last) return;
        if (t - _bubbleGoneAt > RecallWindow) { _lastFaded = null; return; }
        if (_scene.Dragging || _pressed) return;
        if (ShowBubble(last.q, t, recalled: true)) _claudeBubble = last.claude;
    }

    /// <summary>Every frame while shown: follow the shape, fade in and out. True while it is still changing.</summary>
    private bool UpdateBubble(double t)
    {
        Retell(t);
        RecallBubble(t);
        _scene.Talking = Showing;
        if (_bubble == null || _gfx == null) return false;
        if (_scene.State != ToyState.Intact || _scene.Dragging) DismissBubble(t);
        // Held while the cursor is on it or on the shape (brought back if it had started to fade), then a moment more.
        if (BubbleHovered() || !_bubbleClosing && ShapeHovered()) _bubbleEnd = Math.Max(_bubbleEnd, t + HoverGrace);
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
                _lastFaded = _bubbleClosing ? null : (_bubble, _claudeBubble);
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
            : t >= _revealEnd ? _bubbleLen
            : (int)(_bubbleLen * (t - _revealStart) / (_revealEnd - _revealStart));
        try { _gfx.DrawBubble(chars, t >= _revealEnd, tailX, tailDown); }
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
        _layerMoving |= t < _bubbleStart + PopTime || t >= _bubbleEnd;
        return t < _revealEnd || alpha < 1 || scale != 1 || t >= _bubbleEnd;
    }

    /// <summary>
    /// A sticky bubble stays until the user is back: clicked away, read (the cursor rested on it; it then
    /// goes like any other once the cursor leaves), or the session's window brought to the front (looked
    /// for once a second).
    /// </summary>
    private void KeepSticky(double t)
    {
        // A scheduled run's outcome isn't let go by a passing cursor: it waits to be clicked.
        bool read = _bubbleClosing || _stickyProject != ScheduledSticky && BubbleHovered();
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
    /// The side goes by where the shape rests, not by its hops, and with room for a hop to start with; it
    /// then stays there until the box no longer fits, so hopping near the limit doesn't flip it back and forth.
    /// </summary>
    private (Rect box, float tailX, bool tailDown) BubblePlacement()
    {
        Vector2 c = _scene.ViewCenter, rest = _scene.P;
        var area = _scene.Field!.Areas[_scene.Field.AreaFor(rest)];
        double w = _bubbleSize.X, h = _bubbleSize.Y, tail = Graphics.BubbleTail;
        double x = Math.Max(area.Left + 4, Math.Min(c.X - w / 2, area.Right - 4 - w));
        double reach = BubbleGap + tail + h;            // from the shape's center to the box's far edge
        double roomAbove = rest.Y - reach - (area.Top + 4), roomBelow = area.Bottom - 4 - (rest.Y + reach);
        bool down = _bubbleAbove switch
        {
            null => roomAbove >= _scene.MaxHopHeight,
            true => roomAbove >= 0,
            false => roomBelow < 0 && roomAbove >= 0,
        };
        _bubbleAbove = down;
        // Above, a hop may still reach past the top when the shape has moved up since: the box waits at the edge.
        double y = down ? Math.Max(area.Top + 4, c.Y - BubbleGap - tail - h) : c.Y + BubbleGap + tail;
        // Keep the tail clear of the rounded corners; half-DIP steps avoid redrawing for tiny moves.
        float tailX = MathF.Round(Math.Clamp((float)(c.X - x), 17, (float)w - 17) * 2) / 2;
        return (new Rect(x, y, w, h), tailX, down);
    }

    // ------------------------------------------------------------ menu

    private const int MenuExit = 2, MenuDo = 3, MenuFolder = 4, MenuSettings = 5, MenuHelp = 6, MenuClaude = 9, MenuFrequency = 10,
                      MenuQuotesToggle = 14, MenuNotesToggle = 18, MenuDoAgain = 15;

    /// <summary>
    /// The talking group of Settings, two ticks (on when ticked), each with what belongs to it indented and
    /// grayed while it is off: talking by itself, with how often; quoting the notes, with the folder and
    /// Claude's remarks on them.
    /// </summary>
    private void AddQuotesItems(IntPtr menu)
    {
        bool on = _settings.Quotes != QuoteFrequency.Off;
        AppendMenu(menu, MF_STRING | (on ? MF_CHECKED : 0), MenuQuotesToggle, "Say things now and then");
        uint off = on ? 0 : MF_GRAYED;
        var current = on ? _settings.Quotes : _settings.QuotesWhenOn;  // while off, the pace it comes back at
        (QuoteFrequency f, string label)[] options =
        {
            (QuoteFrequency.Rare, "    About every 30 min"),
            (QuoteFrequency.Often, "    About every 10 min"),
        };
        foreach (var (f, label) in options)
            AppendMenu(menu, MF_STRING | off | (current == f ? MF_CHECKED : 0), MenuFrequency + (int)f, label);
        bool notes = NotesQuoted;
        AppendMenu(menu, MF_STRING | (notes ? MF_CHECKED : 0), MenuNotesToggle, "Quotes from my notes");
        string folder = _settings.NotesFolder is { } d ? $" ({Path.GetFileName(d.TrimEnd('\\', '/'))})" : "";
        AppendMenu(menu, MF_STRING | (notes ? 0 : MF_GRAYED), MenuFolder, "    Notes folder…" + folder);
        AddPicksItems(menu);
    }

    /// <summary>The notes are quoted: allowed, and there is a folder to quote.</summary>
    private bool NotesQuoted => _settings.UseNotes && _settings.NotesFolder != null;

    /// <summary>Ask for a notes folder; true if one was picked.</summary>
    private bool PickNotesFolder(double t)
    {
        ForceClickThrough();                            // the dialog is modal: don't block the rest of the screen
        if (FolderPicker.Pick(_hwnd, "Choose a folder of notes to quote from", _settings.NotesFolder) is not { } path) return false;
        _settings.NotesFolder = path;
        _settings.UseNotes = true;
        SaveSettings();
        ApplySettings(t);
        return true;
    }

    /// <summary>
    /// Show Claude activity, in Settings, grayed without Claude Code. Its chime goes with Sounds.
    /// </summary>
    private void AddClaudeItems(IntPtr menu)
    {
        bool shown = ClaudeHooks.InstalledPath() != null;
        uint claude = !ClaudeHooks.Available ? MF_GRAYED : shown ? MF_CHECKED : 0;
        AppendMenu(menu, MF_STRING | claude, MenuClaude, "Show Claude activity");
    }

    /// <summary>
    /// Open the settings file in whatever handles .json; failing that (no association, or the file
    /// couldn't be written), Notepad; failing that, nothing. Runs inside the window procedure, where an
    /// unhandled exception would end the app.
    /// </summary>
    private static void OpenSettingsFile(string? file = null)
    {
        var path = file ?? Settings.FilePath;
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
            case MenuDo:
                DoNow(t);
                return true;
            case MenuDoAgain:
                DoAgain(t);
                return true;
            case MenuFolder:
                PickNotesFolder(t);
                return true;
            case MenuNotesToggle:
                if (NotesQuoted)
                {
                    _settings.UseNotes = false;         // the folder is kept, to come back to
                    SaveSettings();
                    ApplySettings(t);
                    SyncPicksNotes();                   // Claude's picks no longer quote the notes either
                }
                else if (_settings.NotesFolder == null) PickNotesFolder(t);
                else
                {
                    _settings.UseNotes = true;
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
