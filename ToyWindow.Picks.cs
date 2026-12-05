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
/// to say, and says the next pick when the cursor rests on it, until the stock runs out. A refill made
/// after that is kept for Say something only.
/// </summary>
internal sealed partial class ToyWindow
{
    private const double AwayForPicks = 3 * 3600;       // seconds without input that count as being away
    private static readonly TimeSpan MinPickGap = TimeSpan.FromHours(3);    // between automatic requests on coming back
    private const float HoverToHear = 1;                // seconds the cursor rests on it before it says a pick
    private const int MenuPicksToggle = 40;

    private readonly ClaudePicks _picks = new();
    private bool _picksDue = true;                      // starting up counts as coming back
    private bool _picksManual;                          // asked from the menu: say the first (or the failure) at once
    private bool _refillDue;                            // the stock ran out (or the option was turned on): fill it
    private bool _eagerOnArrival;                       // the request was for coming back: offer what it brings
    private bool _picksEager;                           // offering the stock: peek at the cursor, say on hover
    private bool _picksPending;                         // picks waiting to be heard on hover
    private bool _hoverSpoken;                          // a pick was said during this stay of the cursor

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
            else if (DateTime.Now - _picks.LastTried >= MinPickGap)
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

    /// <summary>Which notes the picks may quote: none while quotes from the notes are off.</summary>
    private void SyncPicksNotes() => _picks.NotesFolder = PicksUseNotes ? _settings.NotesFolder : null;

    private void AskPicks() =>
        _picks.Ask(PicksUseNotes ? _quotes.Candidates(recent: 12, total: 40) : new List<(Quote, bool)>());

    /// <summary>Every frame: the cursor has rested on it long enough, so it says the next pick (one per stay).</summary>
    private void PicksHover(double t)
    {
        if (_scene.CursorStay == 0) _hoverSpoken = false;
        if (!_picksPending || _hoverSpoken || _scene.CursorStay < HoverToHear) return;
        if (_scene.State != ToyState.Intact || _scene.Dragging || _pressed || _scene.Dozing) return;
        _hoverSpoken = true;
        // A bubble already up (a quote, a Claude line) gives way at once to the one being asked for.
        // The pick only counts as said once its bubble is actually up.
        SayPick(t);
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
        if (!ShowQuote(q, t)) return false;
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
