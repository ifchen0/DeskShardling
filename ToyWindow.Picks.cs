using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// Today's lines picked by Claude (<see cref="ClaudePicks"/>), a feature of its own next to the quotes:
/// news takes always, and lines from the notes only while quotes from the notes are on (that is the
/// user's leave to quote them). Offered only with Claude Code's CLI installed.
///
/// The picks are a stock, kept between runs: filled when the option is turned on, refilled in the
/// background once the last one is said, so Say something rarely has to wait for Claude. When the user
/// comes back to the computer (the toy starting, or input after a long absence) the stock, fresh or
/// refilled for the occasion, is offered without being pushed: coming back is when the user is busiest,
/// and a timed bubble is easily missed. Instead the toy peeks at the cursor more while it has something
/// to say, and says the next pick when the cursor comes near enough that it watches it, until the stock
/// runs out; never over another bubble, and only a while after the last one is gone. A refill made after
/// that is kept for Say something only.
/// </summary>
internal sealed partial class ToyWindow
{
    private const double AwayForPicks = 3 * 3600;       // seconds without input that count as being away
    private static readonly TimeSpan MinPickGap = TimeSpan.FromHours(3);    // between automatic requests on coming back
    private static readonly TimeSpan FailedPickGap = TimeSpan.FromMinutes(15);  // after a failed one (a usage limit, say)
    private const double NearToHear = 0.5;              // seconds of watching the nearby cursor before it says a pick
    private const double PickCooldown = 60;             // seconds after any bubble is gone before the next pick
    private const int MenuPicksToggle = 40;

    private readonly ClaudePicks _picks = new();
    private bool _picksDue = true;                      // starting up counts as coming back
    private bool _picksManual;                          // asked from the menu: say the first (or the failure) at once
    private bool _refillDue;                            // the stock ran out (or the option was turned on): fill it
    private bool _eagerOnArrival;                       // the request was for coming back: offer what it brings
    private bool _picksEager;                           // offering the stock: peek at the cursor, say when it's near
    private bool _picksPending;                         // picks waiting to be heard when the cursor comes near
    private double _nearSince;                          // since when it could say one: the cursor watched, no bubble

    /// <summary>Whether the option can be offered at all: the CLI installed.</summary>
    private static bool PicksPossible => ClaudePicks.CliAvailable;

    private bool PicksEnabled => _settings.ClaudePicks && PicksPossible;

    /// <summary>Lines from the notes may be among the picks: quotes from them are on and there is a folder.</summary>
    private bool PicksUseNotes => _settings.Quotes != QuoteFrequency.Off && _settings.NotesFolder != null;

    /// <summary>About once a second, from <see cref="QuotesTick"/>.</summary>
    private void PicksTick(double t)
    {
        SyncPicksNotes();
        if (_picks.TakeArrival() is { } arrival)
        {
            if (_eagerOnArrival) _picksEager = arrival.ok;
            _eagerOnArrival = false;
            if (_picksManual)
            {
                _picksManual = false;
                if (!(arrival.ok && SayPick(t))) SayQuote(t, arrival.error);    // failed or brought nothing: a quote instead
            }
        }
        if (_bubbleThinking && !_picksManual) DismissBubble(t);    // nothing is coming to replace the dots
        if (!_picks.HasPending) _picksEager = false;
        _picksPending = PicksEnabled && _picksEager;
        _scene.Eager = _picksPending;

        if (!PicksEnabled || _lastInputTick == 0 || _picks.Asking || (PicksUseNotes && _quotes.Scanning)) return;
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
        }
        else if (_refillDue)
        {
            _refillDue = false;
            AskPicks();
        }
    }

    /// <summary>Long enough since the last request: the usual gap, or a shorter one after a failure.</summary>
    private bool PickGapOver => DateTime.Now - _picks.LastTried >= (_picks.LastFailed ? FailedPickGap : MinPickGap);

    /// <summary>Which notes the picks may quote: none while quotes from the notes are off.</summary>
    private void SyncPicksNotes() => _picks.NotesFolder = PicksUseNotes ? _settings.NotesFolder : null;

    private void AskPicks() =>
        _picks.Ask(PicksUseNotes ? _quotes.Candidates(recent: 12, total: 40) : new List<(Quote, bool)>());

    /// <summary>
    /// Every frame: it has watched the nearby cursor for a moment, so it says the next pick. Never over a
    /// bubble that is up (a Say something, a quote, a Claude line), and only once <see cref="PickCooldown"/>
    /// has passed since the last one went, so nothing follows straight on from another bubble.
    /// </summary>
    private void PicksNear(double t)
    {
        bool can = _picksPending && _bubble == null && t - _bubbleGoneAt >= PickCooldown &&
                   _scene.WatchingCursor && !_pressed && !_scene.Dozing;
        if (!can) { _nearSince = t; return; }
        if (t - _nearSince < NearToHear) return;
        _nearSince = t;
        SayPick(t);                                     // the pick only counts as said once its bubble is up
        _picksPending = _picksEager && _picks.HasPending;
        _scene.Eager = _picksPending;
    }

    /// <summary>
    /// The next pick from the stock, if any is waiting; false if nothing was shown. Saying the last one
    /// has the stock refilled.
    /// </summary>
    private bool SayPick(double t)
    {
        SyncPicksNotes();                               // settings may have changed since the last tick
        if (!PicksEnabled || _picks.Peek() is not { } q) return false;
        // Marked as Claude's, so a pick quoting a note doesn't pass for a plain quote.
        if (!ShowQuote(q with { Source = $"Claude · {q.Source}" }, t)) return false;
        _picks.Commit(q);
        if (!_picks.HasPending) _refillDue = true;
        return true;
    }

    /// <summary>First in Settings → Claude; grayed without Claude Code's CLI.</summary>
    private void AddPicksItems(IntPtr menu)
    {
        uint state = !PicksPossible ? MF_GRAYED : _settings.ClaudePicks ? MF_CHECKED : 0;
        AppendMenu(menu, MF_STRING | state, MenuPicksToggle, "Let Claude pick what to say today");
    }

    private bool OnPicksMenu(int cmd)
    {
        switch (cmd)
        {
            case MenuPicksToggle:
                _settings.ClaudePicks = !_settings.ClaudePicks;
                SaveSettings();
                _refillDue = _settings.ClaudePicks && !_picks.HasPending;  // turned on: fill the stock now
                if (!_settings.ClaudePicks) _picksManual = false;          // turned off: the dots go at the next tick
                return true;
        }
        return false;
    }
}
