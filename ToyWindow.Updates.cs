using System.Numerics;
using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// Update checks: a minute after start and then twice a day, read the latest release on GitHub. A newer
/// one is announced once in a speech bubble (at a moment that won't interrupt) and offered in the
/// menu; nothing is downloaded until the user picks it there.
/// </summary>
internal sealed partial class ToyWindow
{
    private const double FirstCheck = 60, CheckEvery = 12 * 3600;    // seconds
    private const int MenuUpdate = 7, MenuCheckUpdates = 8;

    private readonly Updater _updater = new();
    private double _nextUpdateCheck = FirstCheck;
    private bool _reportCheck;                          // "Check for updates" was picked: say the result
    private bool _oldCleaned;
    private Task<string?>? _install;
    private float _installProgress;                     // written by the download's worker thread
    private double _launchBy = -1;                      // installed: start the new exe once filled, or by this time
    private bool _justUpdated;                          // this run follows an update: say so once settled

    /// <summary>Where to assemble at start (the previous version's spot after an update), if not the usual place.</summary>
    public Vector2? StartAt { get; init; }

    /// <summary>About once a second.</summary>
    private void UpdatesTick(double t)
    {
        if (!_oldCleaned && t > 3) _oldCleaned = Updater.CleanUpOld(); // the previous exe may take a moment to exit

        if (FiguresOn)
        {
            // Both hold back by themselves; the weather first, for what is looked for goes by it.
            if (_settings.CheckWeather) Weather.Refresh();
            if (t > 20) FigureStore.Refill();
        }

        if (_settings.CheckForUpdates && t >= _nextUpdateCheck)
        {
            _nextUpdateCheck = t + CheckEvery;
            _updater.CheckAsync();
        }

        if (_reportCheck && !_updater.Checking)
        {
            _reportCheck = false;
            ShowQuote(_updater.Available is { } r ? new Quote($"Version {r.Version} is out. Right-click → Update to {r.Version}.", "Update")
                    : _updater.LastCheckOk ? new Quote($"Up to date ({Updater.Current}).", "Update")
                    : new Quote("Couldn't reach GitHub to check for updates.", "Update"), t);
            if (_updater.Available is { } seen) RememberNotified(seen);
        }
        else if (_updater.Available is { } rel && _settings.NotifiedVersion != rel.Version.ToString() && _bubble == null && CanTalk(t))
        {
            // Once per version, at a calm moment.
            ShowQuote(new Quote($"DeskShardling {rel.Version} is out. Right-click → Update to {rel.Version}.", "Update"), t);
            RememberNotified(rel);
        }

        if (_justUpdated && t > 2.5)                    // after the entrance
        {
            _justUpdated = false;
            ShowQuote(new Quote($"Now on version {Updater.Current}.\nClick for what's new.", "Update", Link: Updater.CurrentReleasePage), t);
        }
    }

    /// <summary>
    /// Every frame while updating: the water follows the download; once the new exe is in place and the
    /// water is full, start it and leave (it assembles where this one broke apart).
    /// </summary>
    private void UpdateInstall(double t)
    {
        if (_install == null && _launchBy < 0) return;
        _scene.SetProgress(Volatile.Read(ref _installProgress));
        if (_install is { IsCompleted: true } done)
        {
            _install = null;
            if (done.Result == null) _launchBy = t + 4;
            else UpdateFailed(done.Result, t);
        }
        if (_launchBy >= 0 && (_scene.WorkFilled || t >= _launchBy))
        {
            _launchBy = -1;
            var p = _scene.P;
            if (Updater.Launch(FormattableString.Invariant($"--updated {p.X:R} {p.Y:R}")) is { } err) UpdateFailed(err, t);
            else BeginExit();                           // the new version is up: step down
        }
    }

    private void UpdateFailed(string why, double t)
    {
        _scene.EndWork();
        ShowQuote(new Quote($"Update failed: {why}. Opening the download page.", "Update"), t);
        Updater.OpenReleasesPage();
    }

    private void RememberNotified(Release r)
    {
        _settings.NotifiedVersion = r.Version.ToString();
        SaveSettings();
    }

    /// <summary>A newer version, offered in the top menu where it is seen; nothing when there is none.</summary>
    private void AddUpdateOffer(IntPtr menu)
    {
        if (_updater.Available is { } r)
            AppendMenu(menu, MF_STRING | (_install != null || _launchBy >= 0 ? MF_GRAYED : 0), MenuUpdate,
                       Updater.CanInstall ? $"Update to {r.Version}" : $"Get version {r.Version}...");
    }

    /// <summary>"Check for updates" in the Settings submenu, unless an offer already says what a check would.</summary>
    private void AddUpdateCheck(IntPtr menu)
    {
        if (_updater.Available == null)
            AppendMenu(menu, MF_STRING | (_updater.Checking ? MF_GRAYED : 0), MenuCheckUpdates, "Check for updates");
    }

    private bool OnUpdateMenu(int cmd)
    {
        double t = _clock.Elapsed.TotalSeconds;
        switch (cmd)
        {
            case MenuCheckUpdates:
                _updater.CheckAsync();
                _reportCheck = true;
                return true;
            case MenuUpdate when _updater.Available is { } r:
                if (!Updater.CanInstall)
                {
                    Updater.OpenReleasesPage();         // a development build: just point at the download
                    return true;
                }
                ShowQuote(new Quote($"Downloading version {r.Version}...", "Update"), t);
                _installProgress = 0;
                _scene.BeginWork();
                _install = Updater.InstallAsync(r, p => Volatile.Write(ref _installProgress, p));
                return true;
        }
        return false;
    }
}
