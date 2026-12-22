using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// Claude's remarks (<see cref="ClaudePicks"/>): lines of the toy's own, each about another note or
/// recent Claude Code conversation of the user's, with a panel beside it showing which matter it is (see ToyWindow.Panel.cs). Offered only with Claude Code's CLI
/// installed; the notes go along only while they are quoted (that is the user's leave to send them).
///
/// The picks are a stock, kept between runs: filled when the option is turned on, refilled in the
/// background once the last one is said, so Say something rarely finds it empty. When the user comes
/// back to the computer (the toy starting, or input after a long absence) the stock, fresh or refilled
/// for the occasion, is offered without being pushed: coming back is when the user is busiest, and a
/// timed bubble is easily missed. Instead the toy peeks at the cursor more while it has something to
/// say, and says the next pick when the cursor comes near enough that it watches it, until the stock
/// runs out; never over another bubble, only a while after the last one is gone, and at least
/// <see cref="PickGap"/> after the last pick it said by itself. A refill made after
/// that is kept for Say something only.
/// </summary>
internal sealed partial class ToyWindow
{
    private const double AwayForPicks = 3 * 3600;       // seconds without input that count as being away
    private static readonly TimeSpan MinPickGap = TimeSpan.FromHours(3);    // between automatic requests on coming back
    private static readonly TimeSpan FailedPickGap = TimeSpan.FromMinutes(15);  // after a failed one (a usage limit, say)
    private static readonly TimeSpan RefillGap = TimeSpan.FromMinutes(30);      // from one request to the next when the stock runs out
    private const double NearToHear = 0.5;              // seconds of watching the nearby cursor before it says a pick
    private const double PickCooldown = 60;             // seconds after any bubble is gone before the next pick
    private const double PickGap = 10 * 60;             // seconds from one pick said by itself to the next
    private const int MenuPicksToggle = 40;

    private readonly ClaudePicks _picks = new();
    private bool _picksDue = true;                      // starting up counts as coming back
    private bool _refillDue;                            // the stock is empty (said out, a failed request, the option turned on): fill it
    private bool _eagerOnArrival;                       // the request was for coming back: offer what it brings
    private bool _picksEager;                           // offering the stock: peek at the cursor, say when it's near
    private bool _picksPending;                         // picks waiting to be heard when the cursor comes near
    private double _nearSince;                          // since when it could say one: the cursor watched, no bubble
    private double _lastNearPick = double.NegativeInfinity;    // the last pick said by itself (PicksNear)

    /// <summary>Whether the option can be offered at all: the CLI installed.</summary>
    private static bool PicksPossible => ClaudePicks.CliAvailable;

    /// <summary>The notes are quoted: they may go to Claude.</summary>
    private bool PicksUseNotes => NotesQuoted;

    /// <summary>On, with the CLI there. The notes take part only while they are quoted; the transcripts always.</summary>
    private bool PicksEnabled => _settings.ClaudeRemarks && PicksPossible;

    /// <summary>About once a second, from <see cref="QuotesTick"/>.</summary>
    private void PicksTick(double t)
    {
        SyncPicksNotes();
        if (_picks.TakeArrival() is { } arrival)
        {
            if (_eagerOnArrival) _picksEager = arrival.ok;
            _eagerOnArrival = false;
            if (!arrival.ok) _refillDue = true;         // tried again once RefillGap is over
        }
        if (!_picks.HasPending) _picksEager = false;
        _picksPending = PicksEnabled && _picksEager;
        _scene.Eager = _picksPending && t - _lastNearPick >= PickGap;    // peeks more only once it may speak

        if (!PicksEnabled || _lastInputTick == 0 || _picks.Asking || _quotes.Scanning) return;
        double idle = UserInput.SecondsSince(_lastInputTick);
        if (idle > AwayForPicks) _picksDue = true;
        if (_picksDue && idle <= 30)
        {
            _picksDue = false;
            if (_picks.HasPending) _picksEager = true;  // the stock is still fresh: offer it
            else if (PickGapOver)
            {
                _eagerOnArrival = true;
                _refillDue = false;
                AskPicks();
            }
            else _refillDue = true;                     // emptied just before the toy was restarted: the refill is still owed
        }
        else if (_refillDue && DateTime.Now - _picks.LastTried >= RefillGap)   // a stock asked for line by line is soon over
        {
            _refillDue = false;
            AskPicks();
        }
    }

    /// <summary>Long enough since the last request: the usual gap, or a shorter one after a failure.</summary>
    private bool PickGapOver => DateTime.Now - _picks.LastTried >= (_picks.LastFailed ? FailedPickGap : MinPickGap);

    /// <summary>
    /// Which notes the picks may quote: none while quotes from the notes are off. A stock emptied by that
    /// (the notes turned off, or the folder changed) is refilled at once, as if its last pick had been said.
    /// </summary>
    private void SyncPicksNotes()
    {
        string? folder = PicksUseNotes ? _settings.NotesFolder : null;
        if (_picksFolderSynced && folder == _picksFolder) return;
        // Looked at under the folder it had so far (none set yet at the start: nothing to compare).
        bool had = _picksFolderSynced && _picks.HasPending;
        _picks.NotesFolder = _picksFolder = folder;
        _picksFolderSynced = true;
        if (had && !_picks.HasPending && PicksEnabled) _refillDue = true;
    }

    private string? _picksFolder;                       // the notes folder last handed to the picks
    private bool _picksFolderSynced;

    private void AskPicks() => _picks.Ask(PicksUseNotes ? _settings.NotesFolder : null, _settings.Exclude.ToArray());

    /// <summary>
    /// Every frame: it has watched the nearby cursor for a moment, so it says the next pick. Never over a
    /// bubble that is up (a Say something, a quote, a Claude line), and only once <see cref="PickCooldown"/>
    /// has passed since the last one went, so nothing follows straight on from another bubble, and
    /// <see cref="PickGap"/> since the last pick it said this way.
    /// </summary>
    private void PicksNear(double t)
    {
        bool can = _picksPending && !Showing && !_fsHidden && t - _bubbleGoneAt >= PickCooldown && t - _lastNearPick >= PickGap &&
                   _scene.WatchingCursor && _scene.AtRest && !_pressed && !_scene.Dozing;
        if (!can) { _nearSince = t; return; }
        if (t - _nearSince < NearToHear) return;
        _nearSince = t;
        if (SayPick(t)) _lastNearPick = t;              // the pick only counts as said once its bubble is up
        _picksPending = _picksEager && _picks.HasPending;
        _scene.Eager = false;                            // quiet until the gap is over (PicksTick)
    }

    /// <summary>
    /// The next pick from the stock, if any is waiting; false if nothing was shown. Saying the last one
    /// has the stock refilled.
    /// </summary>
    private bool SayPick(double t)
    {
        SyncPicksNotes();                               // settings may have changed since the last tick
        if (!PicksEnabled || !_picks.HasPending) return false;
        _picks.DropSaid();
        if (_picks.Peek() is not { } q) { _refillDue = true; return false; }
        if (!SayLine(q, t)) return false;
        _picks.Commit(q);
        ScheduleQuote(t);                               // the timed lines start their wait over, so they don't follow at once
        if (!_picks.HasPending) _refillDue = true;
        return true;
    }

    /// <summary>Last in the talking group of Settings; grayed without Claude Code's CLI.</summary>
    private void AddPicksItems(IntPtr menu)
    {
        uint state = (!PicksPossible ? MF_GRAYED : 0) | (_settings.ClaudeRemarks ? MF_CHECKED : 0);
        AppendMenu(menu, MF_STRING | state, MenuPicksToggle, "Claude comments on notes and Claude Code");
    }

    private bool OnPicksMenu(int cmd)
    {
        switch (cmd)
        {
            case MenuPicksToggle:
                _settings.ClaudeRemarks = !_settings.ClaudeRemarks;
                SaveSettings();
                _refillDue = _settings.ClaudeRemarks && !_picks.HasPending;  // turned on: fill the stock now
                return true;
        }
        return false;
    }
}
