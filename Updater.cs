using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace DeskShardling;

/// <summary>A newer release on GitHub: its version, tag and the zip to download.</summary>
public sealed record Release(Version Version, string Tag, string ZipUrl);

/// <summary>
/// Looks for a newer release on GitHub and installs it on request. Installing swaps the exe without
/// any helper process: a running exe may be renamed, so this one steps aside as *.old.exe, the new one
/// takes its name and is started, and this one exits; the new instance deletes the old file.
/// Nothing is installed without the user asking (the menu item); checking only reads the release list.
/// </summary>
internal sealed class Updater
{
    public const string Repo = "ifchen0/DeskShardling";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";
    private const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";

    private static readonly HttpClient Http = CreateClient();
    private Task? _check;
    private Release? _available;

    private static HttpClient CreateClient()
    {
        // System proxy and certificate store, like any other app on the machine.
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DeskShardling"); // GitHub's API requires one
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    /// <summary>This build's version (major.minor.build).</summary>
    public static Version Current
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    /// <summary>
    /// Whether this copy can replace itself: a published single-file exe. A development build
    /// (with DeskShardling.dll beside it) is only told about updates.
    /// </summary>
    public static bool CanInstall =>
        Environment.ProcessPath is { } exe &&
        !File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "DeskShardling.dll"));

    /// <summary>The newer release found by the last check, if any.</summary>
    public Release? Available => Volatile.Read(ref _available);

    public bool Checking => _check is { IsCompleted: false };

    /// <summary>Whether the last check completed (false: still running, never ran, or failed).</summary>
    public bool LastCheckOk { get; private set; }

    /// <summary>Ask GitHub for the latest release in the background.</summary>
    public void CheckAsync()
    {
        if (Checking) return;
        _check = Task.Run(async () =>
        {
            try
            {
                using var doc = JsonDocument.Parse(await Http.GetStringAsync(LatestApi));
                var root = doc.RootElement;
                string tag = root.GetProperty("tag_name").GetString() ?? "";
                if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) { LastCheckOk = false; return; }
                string? zip = null;
                foreach (var asset in root.GetProperty("assets").EnumerateArray())
                {
                    string url = asset.GetProperty("browser_download_url").GetString() ?? "";
                    if (url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) zip = url;
                }
                version = new Version(version.Major, version.Minor, Math.Max(0, version.Build));
                Volatile.Write(ref _available, zip != null && version > Current ? new Release(version, tag, zip) : null);
                LastCheckOk = true;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                Debug.WriteLine($"update check failed: {e.Message}");
                LastCheckOk = false;
            }
        });
    }

    /// <summary>
    /// Download <paramref name="release"/>, put it in place of this exe and start it. Returns null once
    /// the new version is running (the caller should exit), or why it couldn't (nothing is left changed).
    /// </summary>
    public static async Task<string?> InstallAsync(Release release)
    {
        if (!CanInstall || Environment.ProcessPath is not { } exe) return "this copy can't update itself";
        string dir = Path.GetDirectoryName(exe)!;
        string fresh = Path.Combine(dir, "DeskShardling.new.exe");
        string old = Path.Combine(dir, "DeskShardling.old.exe");
        try
        {
            byte[] zip = await Http.GetByteArrayAsync(release.ZipUrl);
            using (var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
            {
                var entry = archive.Entries.FirstOrDefault(e => e.Name.Equals("DeskShardling.exe", StringComparison.OrdinalIgnoreCase))
                            ?? archive.Entries.FirstOrDefault(e => e.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                if (entry == null) return "the download has no exe in it";
                entry.ExtractToFile(fresh, overwrite: true);
            }
            if (!LooksLikeExe(fresh)) { File.Delete(fresh); return "the download isn't a valid program"; }

            // Swap: this exe steps aside (allowed while running), the new one takes its name.
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            try
            {
                File.Move(fresh, exe);
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = dir });
            }
            catch
            {
                // Put things back as they were.
                if (File.Exists(exe)) File.Delete(exe);
                File.Move(old, exe);
                throw;
            }
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException
                                  or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            try { if (File.Exists(fresh)) File.Delete(fresh); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return e is UnauthorizedAccessException ? "no permission to write next to the program" : e.Message;
        }
    }

    /// <summary>A plausible Windows program: starts with "MZ" and isn't tiny.</summary>
    private static bool LooksLikeExe(string path)
    {
        var info = new FileInfo(path);
        if (info.Length < 1_000_000) return false;
        using var f = info.OpenRead();
        return f.ReadByte() == 'M' && f.ReadByte() == 'Z';
    }

    /// <summary>Remove what an update left behind (the previous exe). Quietly retries later if it's still in use.</summary>
    public static bool CleanUpOld()
    {
        if (Environment.ProcessPath is not { } exe) return true;
        string old = Path.Combine(Path.GetDirectoryName(exe)!, "DeskShardling.old.exe");
        try
        {
            if (File.Exists(old)) File.Delete(old);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static void OpenReleasesPage()
    {
        try { Process.Start(new ProcessStartInfo(ReleasesPage) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
