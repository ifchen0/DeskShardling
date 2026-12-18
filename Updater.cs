using System.Diagnostics;
using System.IO.Compression;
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
    /// Download <paramref name="release"/> and set it down beside this exe as DeskShardling.new.exe,
    /// reporting the download's progress (0..1, from a worker thread) to <paramref name="progress"/>.
    /// Returns null once it is ready (then call <see cref="Launch"/>, which swaps it in), or why it
    /// couldn't (nothing is left changed). This exe isn't touched here.
    /// </summary>
    public static async Task<string?> InstallAsync(Release release, Action<float>? progress = null)
    {
        if (!CanInstall || Environment.ProcessPath is not { } exe) return "this copy can't update itself";
        string fresh = Path.Combine(Path.GetDirectoryName(exe)!, "DeskShardling.new.exe");
        try
        {
            var zip = await DownloadAsync(release.ZipUrl, progress);
            using (var archive = new ZipArchive(zip, ZipArchiveMode.Read))
            {
                var entry = archive.Entries.FirstOrDefault(e => e.Name.Equals("DeskShardling.exe", StringComparison.OrdinalIgnoreCase))
                            ?? archive.Entries.FirstOrDefault(e => e.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                if (entry == null) return "the download has no exe in it";
                entry.ExtractToFile(fresh, overwrite: true);
            }
            if (!LooksLikeExe(fresh)) { File.Delete(fresh); return "the download isn't a valid program"; }
            await Task.Run(LoadAllAssemblies);
            Log.Write($"update: {release.Version} downloaded, ready to replace {Current}");
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException
                                  or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            Log.Write($"update: installing {release.Version} failed: {e}");
            try { if (File.Exists(fresh)) File.Delete(fresh); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return e is UnauthorizedAccessException ? "no permission to write next to the program" : e.Message;
        }
    }

    /// <summary>
    /// The zip in memory, reading it in chunks so progress can be shown. The client's timeout only covers
    /// the response headers here, so the body gets its own.
    /// </summary>
    private static async Task<MemoryStream> DownloadAsync(string url, Action<float>? progress)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? 0;
        var buf = new MemoryStream(total is > 0 and < int.MaxValue ? (int)total : 0);
        await using var net = await resp.Content.ReadAsStreamAsync(cancel.Token);
        var chunk = new byte[81920];
        int n;
        while ((n = await net.ReadAsync(chunk, cancel.Token)) > 0)
        {
            buf.Write(chunk, 0, n);
            if (total > 0) progress?.Invoke(MathF.Min(1, (float)buf.Length / total));
        }
        progress?.Invoke(1);
        buf.Position = 0;
        return buf;
    }

    /// <summary>
    /// Swap in the exe <see cref="InstallAsync"/> set down and start it with <paramref name="args"/>: this
    /// exe steps aside as *.old.exe (allowed while running), the new one takes its name. Null once it is
    /// running (the caller should exit); otherwise the files are put back as they were and the reason returned.
    /// </summary>
    /// <remarks>
    /// A single-file exe reads its bundled assemblies from its own path as they are first needed, so once
    /// renamed this process can't load any it hasn't yet (it dies at the next new one). InstallAsync loaded
    /// them all beforehand, and the rename waits until here, the last step before this process exits.
    /// </remarks>
    public static string? Launch(string args)
    {
        if (Environment.ProcessPath is not { } exe) return "this copy can't update itself";
        string dir = Path.GetDirectoryName(exe)!;
        string fresh = Path.Combine(dir, "DeskShardling.new.exe");
        string old = Path.Combine(dir, "DeskShardling.old.exe");
        bool movedAside = false, movedIn = false;
        try
        {
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            movedAside = true;
            File.Move(fresh, exe);
            movedIn = true;
            var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = dir });
            Updating = true;
            Log.Write($"update: launched the new version (pid {p?.Id})");
            return null;
        }
        catch (Exception e)                             // anything: the files must go back as they were
        {
            try
            {
                if (movedIn) File.Move(exe, fresh);
                if (movedAside) File.Move(old, exe);
            }
            catch (Exception e2) when (e2 is IOException or UnauthorizedAccessException) { }
            Log.Write($"update: launching the new version failed: {e}");
            return e is UnauthorizedAccessException ? "no permission to write next to the program" : e.Message;
        }
    }

    /// <summary>
    /// Load every assembly this program can reach, so none has to be read from the exe after it is renamed.
    /// Done once per update, on a worker thread; the process exits soon after.
    /// </summary>
    private static void LoadAllAssemblies()
    {
        var seen = new HashSet<string>(AppDomain.CurrentDomain.GetAssemblies().Select(a => a.FullName!));
        var pending = new Stack<Assembly>(AppDomain.CurrentDomain.GetAssemblies());
        while (pending.Count > 0)
            foreach (var name in pending.Pop().GetReferencedAssemblies())
            {
                if (!seen.Add(name.FullName)) continue;
                try { pending.Push(Assembly.Load(name)); }
                catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException) { }
            }
    }

    /// <summary>This run has started its replacement and is on its way out.</summary>
    public static bool Updating { get; private set; }

    /// <summary>Whether this run follows an update: the previous exe is still beside this one, not yet cleaned up.</summary>
    public static bool JustUpdated =>
        Environment.ProcessPath is { } exe && File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "DeskShardling.old.exe"));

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
            if (File.Exists(old))
            {
                File.Delete(old);
                Log.Write("update: removed the previous exe");
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The release page of the version running: what's new in it.</summary>
    public static string CurrentReleasePage => $"https://github.com/{Repo}/releases/tag/v{Current}";

    public static void OpenReleasesPage() => OpenPage(ReleasesPage);

    public static void OpenPage(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
