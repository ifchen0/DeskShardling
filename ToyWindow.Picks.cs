using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// Today's lines picked by Claude (<see cref="ClaudePicks"/>): asked for when the user starts using the
/// computer (the toy starting, or input after a long absence) or from the menu, so the result is seen
/// soon after it costs anything. Picks are said before random quotes; the first comes soon after it arrives.
/// </summary>
internal sealed partial class ToyWindow
{
    private const double AwayForPicks = 3 * 3600;       // seconds without input that count as being away
    private static readonly TimeSpan MinPickGap = TimeSpan.FromHours(3);    // between automatic requests
    private const double FirstPickDelay = 20;           // seconds after picks arrive before the first is said
    private const int MenuPicksToggle = 40, MenuPicksNow = 41;

    private readonly ClaudePicks _picks = new();
    private bool _picksDue = true;                      // starting up counts as coming back
    private bool _picksManual;                          // asked from the menu: say the first (or the failure) at once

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
            else if (arrival.ok) _nextQuote = Math.Min(_nextQuote, t + FirstPickDelay);
        }

        if (!PicksEnabled || _settings.Quotes == QuoteFrequency.Off || _lastInputTick == 0) return;
        double idle = UserInput.SecondsSince(_lastInputTick);
        if (idle > AwayForPicks) _picksDue = true;
        if (!_picksDue || idle > 30 || _quotes.Count == 0 || _quotes.Scanning || _picks.Asking) return;
        _picksDue = false;
        if (DateTime.Now - _picks.LastAsked >= MinPickGap) AskPicks();
    }

    private void AskPicks() => _picks.Ask(_quotes.Candidates(recent: 12, total: 40));

    /// <summary>The next line to say: one of today's picks, else a random quote.</summary>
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
