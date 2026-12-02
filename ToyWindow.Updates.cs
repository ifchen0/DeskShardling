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

    /// <summary>About once a second.</summary>
    private void UpdatesTick(double t)
    {
        if (!_oldCleaned && t > 3) _oldCleaned = Updater.CleanUpOld(); // the previous exe may take a moment to exit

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

        if (_install is { IsCompleted: true } done)
        {
            _install = null;
            if (done.Result == null) DestroyWindow(_hwnd);  // the new version is up: step down
            else
            {
                ShowQuote(new Quote($"Update failed: {done.Result}. Opening the download page.", "Update"), t);
                Updater.OpenReleasesPage();
            }
        }
    }

    private void RememberNotified(Release r)
    {
        _settings.NotifiedVersion = r.Version.ToString();
        SaveSettings();
    }

    private void AddUpdateMenu(IntPtr menu)
    {
        if (_updater.Available is { } r)
            AppendMenu(menu, MF_STRING | (_install != null ? MF_GRAYED : 0), MenuUpdate,
                       Updater.CanInstall ? $"Update to {r.Version}" : $"Get version {r.Version}...");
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
                _install = Updater.InstallAsync(r);
                return true;
        }
        return false;
    }
}
