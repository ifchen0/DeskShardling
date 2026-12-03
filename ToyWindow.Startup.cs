using Microsoft.Win32;
using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// "Start with Windows": a value under the current user's Run key, so no admin rights are needed.
/// Only for the published single-file exe; a development build would register a path under bin\.
/// </summary>
internal sealed partial class ToyWindow
{
    private const int MenuStartup = 20;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // Where Task Manager's Startup apps page records an entry it was told to disable.
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string RunName = "DeskShardling";

    /// <summary>Registered, and not disabled in Task Manager.</summary>
    private static bool StartsWithWindows()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        if (run?.GetValue(RunName) is not string) return false;
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        // First byte even (02, 06): enabled; odd (03, 07): disabled. Absent counts as enabled.
        return approved?.GetValue(RunName) is not byte[] { Length: > 0 } b || (b[0] & 1) == 0;
    }

    private static void SetStartsWithWindows(bool on)
    {
        using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (on) run.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
            else run.DeleteValue(RunName, throwOnMissingValue: false);
        }
        // Drop Task Manager's "disabled" mark too, or the entry stays switched off.
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(RunName, throwOnMissingValue: false);
    }

    /// <summary>
    /// At start: if registered for an exe that is gone (it was moved), point it here. A copy that still
    /// exists is left alone, so running a second copy (say, a fresh build) doesn't take over startup.
    /// Task Manager's disable mark is kept separately under the same name, so a switched-off entry stays off.
    /// </summary>
    private static void RepairStartupPath()
    {
        if (!Updater.CanInstall || Environment.ProcessPath is not { } exe) return;
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (run?.GetValue(RunName) is not string cmd) return;
            string registered = cmd.Trim('"');
            if (!string.Equals(registered, exe, StringComparison.OrdinalIgnoreCase) && !File.Exists(registered))
                run.SetValue(RunName, $"\"{exe}\"");
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }

    private void AddStartupMenu(IntPtr menu)
    {
        bool on;
        try { on = StartsWithWindows(); }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { on = false; }
        AppendMenu(menu, MF_STRING | (on ? MF_CHECKED : 0) | (Updater.CanInstall ? 0 : MF_GRAYED), MenuStartup, "Start with Windows");
    }

    private bool OnStartupMenu(int cmd)
    {
        if (cmd != MenuStartup) return false;
        try { SetStartsWithWindows(!StartsWithWindows()); }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            ShowQuote(new Quote("Couldn't change the startup setting.", "Startup"), _clock.Elapsed.TotalSeconds);
        }
        return true;
    }
}
