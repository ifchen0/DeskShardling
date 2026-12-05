using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// Today's lines picked by Claude (<see cref="ClaudePicks"/>), a feature of its own next to the quotes:
/// news takes always, and lines from the notes only while quotes from the notes are on (that is the
/// user's leave to quote them). Offered only with Claude Code's CLI installed. Asked for
/// when the user starts using the computer (the toy starting, or input after a long absence) or from the
/// menu. Picks are never pushed: coming back is when the user is busiest, and a timed bubble is easily
/// missed. Instead the toy peeks at the cursor more while it has something to say, and says the next
/// pick when the cursor rests on it.
/// </summary>
internal sealed partial class ToyWindow
{
    private const double AwayForPicks = 3 * 3600;       // seconds without input that count as being away
    private static readonly TimeSpan MinPickGap = TimeSpan.FromHours(3);    // between automatic requests
    private const float HoverToHear = 1;                // seconds the cursor rests on it before it says a pick
    private const int MenuPicksToggle = 40, MenuPicksNow = 41;

    private readonly ClaudePicks _picks = new();
    private bool _picksDue = true;                      // starting up counts as coming back
    private bool _picksManual;                          // asked from the menu: say the first (or the failure) at once
    private bool _picksPending;                         // picks waiting to be heard
    private bool _hoverSpoken;                          // a pick was said during this stay of the cursor

    /// <summary>Whether the option can be offered at all: the CLI installed.</summary>
    private static bool PicksPossible => ClaudePicks.CliAvailable;

    private bool PicksEnabled => _settings.ClaudePicks && PicksPossible;

    /// <summary>Lines from the notes may be among the picks: quotes from them are on and there is a folder.</summary>
    private bool PicksUseNotes => _settings.Quotes != QuoteFrequency.Off && _settings.NotesFolder != null;

    /// <summary>About once a second, from <see cref="QuotesTick"/>.</summary>
    private void PicksTick(double t)
    {
        if (_picks.TakeArrival() is { } arrival && _picksManual)
        {
            _picksManual = false;
            if (!arrival.ok) ShowQuote(new Quote($"Claude didn't pick anything ({arrival.error}).", "DeskShardling"), t);
            else if (_picks.Peek() is { } q && ShowQuote(q, t)) _picks.Commit(q);
        }
        _picksPending = PicksEnabled && _picks.HasPending;
        _scene.Eager = _picksPending;

        if (!PicksEnabled || _lastInputTick == 0) return;
        double idle = UserInput.SecondsSince(_lastInputTick);
        if (idle > AwayForPicks) _picksDue = true;
        if (!_picksDue || idle > 30 || (PicksUseNotes && _quotes.Scanning) || _picks.Asking) return;
        _picksDue = false;
        if (DateTime.Now - _picks.LastTried >= MinPickGap) AskPicks();
    }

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
        if (_picks.Peek() is { } q && ShowQuote(q, t)) _picks.Commit(q);
        _picksPending = _picks.HasPending;
        _scene.Eager = _picksPending;
    }

    /// <summary>"Say something": one of today's picks if any are waiting, else a random quote. False if nothing was shown.</summary>
    private bool SayPick(double t)
    {
        if (!PicksEnabled || _picks.Peek() is not { } q) return false;
        if (!ShowQuote(q, t)) return false;
        _picks.Commit(q);
        return true;
    }

    /// <summary>In the speech group, after the quotes; hidden without Claude Code's CLI.</summary>
    private void AddPicksItems(IntPtr menu)
    {
        if (!PicksPossible) return;
        AppendMenu(menu, MF_STRING | (_settings.ClaudePicks ? MF_CHECKED : 0), MenuPicksToggle, "Let Claude pick what to say today");
    }

    private void AddPicksNow(IntPtr menu)
    {
        if (!PicksEnabled) return;
        AppendMenu(menu, MF_STRING | (_picks.Asking ? MF_GRAYED : 0), MenuPicksNow,
                   _picks.Asking ? "Claude is picking…" : "Ask Claude what to say now");
    }

    private bool OnPicksMenu(int cmd)
    {
        switch (cmd)
        {
            case MenuPicksToggle:
                _settings.ClaudePicks = !_settings.ClaudePicks;
                SaveSettings();
                _picksDue = _settings.ClaudePicks;      // turned on: pick for today while the user is here
                return true;
            case MenuPicksNow:
                _picksManual = true;
                AskPicks();
                return true;
        }
        return false;
    }
}
