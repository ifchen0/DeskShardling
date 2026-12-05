using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// Today's lines picked by Claude (<see cref="ClaudePicks"/>): asked for when the user starts using the
/// computer (the toy starting, or input after a long absence) or from the menu. Picks are never pushed:
/// coming back is when the user is busiest, and a timed bubble is easily missed. Instead the toy peeks at
/// the cursor more while it has something to say, and says the next pick when the cursor rests on it.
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

    private bool PicksEnabled => _settings.ClaudePicks && ClaudeHooks.Available && _settings.NotesFolder != null;

    /// <summary>About once a second, from <see cref="QuotesTick"/>.</summary>
    private void PicksTick(double t)
    {
        if (_picks.TakeArrival() is { } arrival)
        {
            if (_picksManual)
            {
                _picksManual = false;
                if (arrival.ok) SayNow(t);
                else ShowQuote(new Quote($"Claude didn't pick anything ({arrival.error}).", "DeskShardling"), t);
            }
        }
        _picksPending = _settings.ClaudePicks && _picks.HasPending;
        _scene.Eager = _picksPending;

        if (!PicksEnabled || _settings.Quotes == QuoteFrequency.Off || _lastInputTick == 0) return;
        double idle = UserInput.SecondsSince(_lastInputTick);
        if (idle > AwayForPicks) _picksDue = true;
        if (!_picksDue || idle > 30 || _quotes.Count == 0 || _quotes.Scanning || _picks.Asking) return;
        _picksDue = false;
        if (DateTime.Now - _picks.LastAsked >= MinPickGap) AskPicks();
    }

    private void AskPicks() => _picks.Ask(_quotes.Candidates(recent: 12, total: 40));

    /// <summary>Every frame: the cursor has rested on it long enough, so it says the next pick (one per stay).</summary>
    private void PicksHover(double t)
    {
        if (_scene.CursorStay == 0) _hoverSpoken = false;
        if (!_picksPending || _hoverSpoken || _scene.CursorStay < HoverToHear) return;
        if (_scene.State != ToyState.Intact || _scene.Dragging || _pressed || _scene.Dozing) return;
        // A bubble already up (a quote, a Claude line) gives way at once to the one being asked for.
        if (_picks.Next() is not { } q) return;
        _hoverSpoken = true;
        ShowQuote(q, t);
        _picksPending = _picks.HasPending;
        _scene.Eager = _picksPending;
    }

    /// <summary>"Say something": one of today's picks if any are waiting, else a random quote.</summary>
    private Quote? NextQuote() => (_settings.ClaudePicks ? _picks.Next() : null) ?? _quotes.Next();

    private void AddPicksItems(IntPtr menu)
    {
        uint grayed = ClaudeHooks.Available ? 0 : MF_GRAYED;
        AppendMenu(menu, MF_STRING | grayed | (_settings.ClaudePicks ? MF_CHECKED : 0), MenuPicksToggle, "Let Claude pick today's quotes");
    }

    private void AddPicksNow(IntPtr menu)
    {
        if (!PicksEnabled) return;
        AppendMenu(menu, MF_STRING | (_picks.Asking ? MF_GRAYED : 0), MenuPicksNow,
                   _picks.Asking ? "Claude is picking…" : "Pick today's quotes now");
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
                if (_quotes.Count == 0) SayNow(_clock.Elapsed.TotalSeconds);    // explains why there is nothing
                else
                {
                    _picksManual = true;
                    AskPicks();
                }
                return true;
        }
        return false;
    }
}
