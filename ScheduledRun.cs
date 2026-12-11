using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace DeskShardling;

/// <summary>
/// A prompt the chat runs by itself: at <see cref="At"/> (local time, "HH:mm") on <see cref="Days"/>
/// ("Daily", "Weekdays", or days such as "Mon,Thu"). Once a day at most: if the toy wasn't running at that
/// time (or the computer slept), it runs when the toy next looks, the same day; a day missed whole is skipped.
/// </summary>
public sealed class ScheduledTask
{
    public string Prompt { get; set; } = "";
    public string At { get; set; } = "09:00";
    public string Days { get; set; } = "Daily";

    /// <summary>Due now, unless it already ran today (<paramref name="lastRun"/>: the day it last ran, "yyyy-MM-dd").</summary>
    public bool Due(DateTime now, string? lastRun)
    {
        if (lastRun == Today(now)) return false;
        if (!TimeSpan.TryParseExact(At.Trim(), @"h\:mm", CultureInfo.InvariantCulture, out var at)) return false;
        return now.TimeOfDay >= at && OnDay(now.DayOfWeek);
    }

    /// <summary>One menu line: when, then what.</summary>
    public string Describe()
    {
        string what = Prompt.ReplaceLineEndings(" ").Trim();
        if (what.Length > 40) what = what[..39] + "…";
        return $"{Days.Trim()} {At.Trim()}\t{what}";
    }

    private bool OnDay(DayOfWeek day)
    {
        string d = Days.Trim();
        if (d.Length == 0 || d.Equals("Daily", StringComparison.OrdinalIgnoreCase)) return true;
        if (d.Equals("Weekdays", StringComparison.OrdinalIgnoreCase)) return day is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
        string name = day.ToString()[..3];
        return d.Split(',', ';', ' ').Any(p => p.Trim().Length >= 3 && name.Equals(p.Trim()[..3], StringComparison.OrdinalIgnoreCase));
    }

    public static string Today(DateTime now) => now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>
/// The schedule, in a file of its own next to the settings (schedule.json), edited by hand: read afresh
/// whenever it changes, so edits count while the toy runs, and never written by the toy except to start it.
/// </summary>
internal static class ScheduleFile
{
    public static string FilePath =>
        Path.Combine(Path.GetDirectoryName(Settings.FilePath)!, "schedule.json");

    private const string Template =
        "// Prompts DeskShardling runs by itself while \"Double-click to chat with Claude\" is on.\n" +
        "// Each one: what to send (a /skill or any prompt), At (local time \"HH:mm\"),\n" +
        "// Days (\"Daily\", \"Weekdays\", or days such as \"Mon,Thu\"). At most once a day.\n" +
        "// Example: { \"Prompt\": \"/my-skill\", \"At\": \"09:00\", \"Days\": \"Weekdays\" }\n" +
        "[\n]\n";

    private static readonly JsonSerializerOptions Json = new()
    {
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        PropertyNameCaseInsensitive = true,
    };

    private static DateTime _readTime;
    private static List<ScheduledTask> _tasks = new();
    private static bool _broken;

    /// <summary>The tasks, read again if the file changed; broken: the file couldn't be read as a schedule.</summary>
    public static (List<ScheduledTask> tasks, bool broken) Load()
    {
        try
        {
            var time = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : default;
            if (time == _readTime) return (_tasks, _broken);
            _readTime = time;
            _broken = false;
            _tasks = time == default ? new()
                : JsonSerializer.Deserialize<List<ScheduledTask>>(File.ReadAllText(FilePath), Json) ?? new();
            _tasks.RemoveAll(s => s == null || string.IsNullOrWhiteSpace(s.Prompt));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            _tasks = new();
            _broken = true;
        }
        return (_tasks, _broken);
    }

    /// <summary>Write the commented empty schedule, if there is no file yet.</summary>
    public static void EnsureExists()
    {
        try
        {
            if (File.Exists(FilePath)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, Template);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>A scheduled run that ended: its chat session, what it ran, and the line to say about it.</summary>
public sealed class ScheduledResult
{
    public string Session { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string Line { get; set; } = "";
}

/// <summary>
/// One scheduled prompt run through the CLI on a background thread, as a chat session of its own (in the
/// chat's folder, with the user's settings and auto mode, so the chat can carry it on later). Nobody is
/// there to answer permissions: what auto mode won't pass is refused, and Claude is told to stop and ask
/// in its reply instead, ending with a short line for the bubble.
/// </summary>
internal sealed class ScheduledRun
{
    private const int Timeout = 60 * 60 * 1000;          // ms: a run longer than this is stopped
    private const int LineMax = 90;

    private const string Instructions =
        "This conversation was started by a schedule, and the user may be away. Do every step you can without them. " +
        "Where the work needs their decision, a confirmation or a sign-in, stop there and ask; they will answer later " +
        "in this same conversation. End your reply with one last line of the form \"Bubble: <text>\", at most 60 " +
        "characters, in the language of your reply: what you need from them, or, if nothing, what was done in brief.";

    public string Session { get; } = Guid.NewGuid().ToString();
    public string Prompt { get; }
    private readonly Task<string> _work;

    public ScheduledRun(string prompt, Action wake)
    {
        Prompt = prompt;
        _work = Task.Run(() =>
        {
            try { return Run(); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                return $"Couldn't run: {e.Message}";
            }
            finally { wake(); }
        });
    }

    /// <summary>The bubble's line once it has ended, else null.</summary>
    public string? Line => _work.IsCompleted ? _work.Result : null;

    private string Run()
    {
        if (ClaudePicks.CliPath is not { } cli) return "Couldn't run: Claude Code's CLI is not on the PATH.";
        Directory.CreateDirectory(ClaudeChat.Folder);
        var psi = new ProcessStartInfo(cli)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = ClaudeChat.Folder,
        };
        var args = new List<string>
        {
            "-p", "--output-format", "json", "--session-id", Session,
            "--setting-sources", "user,project,local",
            "--permission-mode", "auto",
            "--disallowedTools", "AskUserQuestion",
            "--append-system-prompt", Instructions,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("claude did not start");
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.StandardInput.Write(Prompt);
        p.StandardInput.Close();
        if (!p.WaitForExit(Timeout))
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return "Took over an hour, so I stopped it.";
        }
        string output = stdout.Result;
        if (output.Trim().Length == 0) return Clip($"Failed: {stderr.Result.Trim()}");
        return BubbleLine(output);
    }

    /// <summary>The reply's "Bubble:" line, or what went wrong.</summary>
    private static string BubbleLine(string output)
    {
        string text;
        try
        {
            using var doc = JsonDocument.Parse(output);
            var root = doc.RootElement;
            text = root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() ?? "" : "";
            if (root.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True)
                return Clip($"Failed: {(text.Length > 0 ? text : root.TryGetProperty("subtype", out var st) ? st.ToString() : "unknown")}");
        }
        catch (JsonException) { return "Ended, but its answer couldn't be read."; }
        foreach (var raw in text.Split('\n').Reverse())
        {
            string line = raw.Trim().Trim('*', '`', '_', ' ');
            if (line.StartsWith("Bubble:", StringComparison.OrdinalIgnoreCase) &&
                Clip(line["Bubble:".Length..].Trim().Trim('*', '`', '_', '"', ' ')) is { Length: > 0 } said)
                return said;
        }
        return "Done.";
    }

    private static string Clip(string s)
    {
        s = s.ReplaceLineEndings(" ").Trim();
        return s.Length > LineMax ? s[..(LineMax - 1)].TrimEnd() + "…" : s;
    }
}
