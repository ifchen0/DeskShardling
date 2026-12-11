using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// Scheduled prompts (<see cref="Settings.Schedule"/>): run one at a time in the background while the chat is
/// on, the swirl showing meanwhile; each one's outcome waits until the user is here and the bubble is free,
/// then says its line. A double-click opens that run's chat, to answer what it asks. An outcome stays until
/// its chat is opened: a bubble clicked away or gone otherwise is said again when the user comes back from
/// being away, or a while later.
/// </summary>
internal sealed partial class ToyWindow
{
    private const double ScheduleCheckGap = 30;         // seconds between looks for a run that is due
    private const double ScheduleAskAgain = 15 * 60;    // seconds before an outcome not opened is said again
    private const string ScheduledSticky = "\0scheduled";   // what a run's line waits on: being clicked

    private ScheduledRun? _scheduled;
    private double _scheduleCheckedAt = double.NegativeInfinity;
    private string? _scheduleShown;                     // the session whose outcome the bubble is saying
    private double _scheduleAgainAt;                    // no outcome is said before this
    private bool _scheduleAway;

    /// <summary>Hook events of the run under way are its own business: its outcome is told when it ends.</summary>
    private bool IsScheduledSession(string session) => _scheduled != null && _scheduled.Session == session;

    /// <summary>A chat was opened: a scheduled run's outcome waiting in it has been taken up.</summary>
    private void ScheduleOpened(string session)
    {
        if (_settings.ScheduleWaiting.RemoveAll(w => w.Session == session) > 0) SaveSettings();
    }

    private void ScheduleTick(double t)
    {
        if (_scheduled is { Line: { } line } done)
        {
            _scheduled = null;
            // A newer outcome of the same prompt makes the older one moot.
            _settings.ScheduleWaiting.RemoveAll(w => w.Prompt == done.Prompt);
            _settings.ScheduleWaiting.Add(new ScheduledResult { Session = done.Session, Prompt = done.Prompt, Line = line });
            SaveSettings();
        }
        if (_scheduled != null) _scene.Stirring = true;
        else if (_claude == null) _scene.Stirring = false;   // ClaudeTick sets it only with the hooks' feed
        if (!ChatEnabled) return;

        if (_scheduled == null && t - _scheduleCheckedAt >= ScheduleCheckGap)
        {
            _scheduleCheckedAt = t;
            var now = DateTime.Now;
            if (_settings.Schedule.Find(s => s.Due(now)) is { } task)
            {
                task.LastRun = ScheduledTask.Today(now);  // set first: a run that fails isn't retried all day
                SaveSettings();
                _scheduled = new ScheduledRun(task.Prompt.Trim(), () => PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero));
            }
        }

        // The bubble saying an outcome went without its chat being opened: say it again later.
        if (_scheduleShown != null && _bubble?.ChatSession != _scheduleShown)
        {
            _scheduleShown = null;
            _scheduleAgainAt = t + ScheduleAskAgain;
        }
        // Back from being away: no need to wait for the rest of the while.
        bool away = _lastInputTick != 0 && UserInput.SecondsSince(_lastInputTick) > AwayDay;
        if (_scheduleAway && !away) _scheduleAgainAt = 0;
        _scheduleAway = away;

        // Said once the user is here and nothing else is in the bubble or waiting for it.
        if (_settings.ScheduleWaiting.Count == 0 || _scheduleShown != null || t < _scheduleAgainAt ||
            _bubble != null || _claudeNext != null || !CanShowClaude()) return;
        var next = _settings.ScheduleWaiting[0];
        ShowClaudeLine(next.Line, $"Scheduled · {next.Prompt}", t, stickyFor: ScheduledSticky, chat: next.Session);
        if (_bubble?.ChatSession == next.Session) _scheduleShown = next.Session;
    }
}
