using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace DeskShardling;

/// <summary>
/// Lines for today, chosen by Claude: a handful of candidate quotes from the notes go to the Claude Code
/// CLI with the date, and back come the few that fit today, each with a short remark. Runs rarely (when
/// the user comes back to the computer, or on request), in the background, isolated from the user's own
/// Claude Code setup: its own working folder, no user settings (so no hooks), no CLAUDE.md, no tools,
/// no MCP servers, no saved session. Picks not yet shown are kept on disk; every exchange is logged there.
/// </summary>
internal sealed class ClaudePicks
{
    private const string Model = "sonnet";
    private const int MaxPicks = 4;
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(12);    // older picks no longer fit "today"

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShardling", "claude");
    private static string StatePath => Path.Combine(Folder, "picks.json");
    private static string LogPath => Path.Combine(Folder, "log.txt");

    private sealed record State(DateTime Asked, List<Quote> Picks);

    private readonly object _lock = new();
    private State _state;
    private Task? _task;
    private bool _arrived;
    private string? _error;

    public ClaudePicks()
    {
        _state = LoadState();
        if (DateTime.Now - _state.Asked > KeepFor) _state = _state with { Picks = new() };
    }

    public DateTime LastAsked { get { lock (_lock) return _state.Asked; } }

    public bool Asking => _task is { IsCompleted: false };

    /// <summary>Ask in the background. Ignored while a request is already running.</summary>
    public void Ask(IReadOnlyList<(Quote q, bool recent)> candidates)
    {
        if (Asking || candidates.Count == 0) return;
        var now = DateTime.Now;
        lock (_lock) _state = _state with { Asked = now };
        _task = Task.Run(() =>
        {
            var (picks, error) = Run(candidates, now, log: true);
            lock (_lock)
            {
                if (picks != null) _state = new State(now, picks);
                _error = error;
                _arrived = true;
                SaveState(_state);
            }
        });
    }

    /// <summary>Once per finished request: whether it brought picks, and the reason if it didn't.</summary>
    public (bool ok, string? error)? TakeArrival()
    {
        lock (_lock)
        {
            if (!_arrived) return null;
            _arrived = false;
            return (_error == null, _error);
        }
    }

    /// <summary>The next unshown pick, or null.</summary>
    public Quote? Next()
    {
        lock (_lock)
        {
            if (_state.Picks.Count == 0 || DateTime.Now - _state.Asked > KeepFor) return null;
            var q = _state.Picks[0];
            _state.Picks.RemoveAt(0);
            SaveState(_state);
            return q;
        }
    }

    // ------------------------------------------------------------ the request

    /// <summary>One synchronous request: the picks, or null and why not.</summary>
    public static (List<Quote>? picks, string? error) Run(IReadOnlyList<(Quote q, bool recent)> candidates, DateTime now, bool log)
    {
        string prompt = BuildPrompt(candidates, now);
        string? output = null, error;
        try
        {
            Directory.CreateDirectory(Folder);
            (output, error) = Invoke(prompt);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            error = e.Message;
        }

        List<Quote>? picks = null;
        string? cost = null;
        if (output != null)
        {
            (picks, cost, error) = Parse(output, candidates);
        }
        if (log) Log(now, prompt, output, error, cost, picks);
        return (picks, error);
    }

    private static string BuildPrompt(IReadOnlyList<(Quote q, bool recent)> candidates, DateTime now)
    {
        var sb = new StringBuilder();
        sb.AppendLine("A tiny glass-cube desktop toy now and then says a line from its owner's own notes in a speech bubble.");
        sb.AppendLine("Pick the lines it says today.");
        sb.AppendLine();
        sb.AppendLine($"Now: {now.ToString("dddd yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} local time; region: {RegionName()}.");
        sb.AppendLine();
        sb.AppendLine($"Choose up to {MaxPicks} candidates that fit today best: the season, the day of the week, the time of day, " +
                      "a holiday or event around this date, or what the owner has been writing about lately (marked \"recent\": " +
                      "from notes edited in the last two weeks). A weak fit is worse than none: choose fewer if few fit.");
        sb.AppendLine("For each, write a short remark the toy adds after the quote: why it fits today, or a reaction to it. " +
                      "At most 25 CJK characters or 50 Latin characters. Same language as the quote; Chinese means Traditional " +
                      "Chinese as written in Taiwan. Dry and light, not cheesy; no emoji, no greetings, don't explain the quote, " +
                      "don't mention being an AI or a toy.");
        sb.AppendLine("Reply with JSON only, best first: [{\"n\": <candidate number>, \"say\": \"<remark>\"}]");
        sb.AppendLine();
        sb.AppendLine("Candidates:");
        for (int i = 0; i < candidates.Count; i++)
        {
            var (q, recent) = candidates[i];
            sb.AppendLine($"{i + 1}. {(recent ? "[recent] " : "")}({q.Source}) {q.Text.Replace('\n', ' ')}");
        }
        return sb.ToString();
    }

    private static string RegionName()
    {
        try { return RegionInfo.CurrentRegion.EnglishName; }
        catch (ArgumentException) { return "unknown"; }
    }

    /// <summary>Run the CLI with the prompt on stdin; its JSON output, or the reason there is none.</summary>
    private static (string? output, string? error) Invoke(string prompt)
    {
        var psi = new ProcessStartInfo("claude")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Folder,
        };
        foreach (var a in new[]
        {
            "-p", "--output-format", "json", "--model", Model,
            "--system-prompt", "You choose and annotate lines for a desktop toy. Follow the requested output format exactly.",
            // Only this folder's settings: the user's hooks (which would report this call) are not loaded.
            "--setting-sources", "project",
            // Nor any CLAUDE.md: they are the user's instructions for their own work, not for this.
            "--settings", "{\"claudeMdExcludes\":[\"**/CLAUDE.md\"]}",
            "--no-session-persistence", "--strict-mcp-config", "--tools", "",
        })
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("claude did not start");
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.StandardInput.Write(prompt);
        p.StandardInput.Close();
        if (!p.WaitForExit(Timeout))
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return (null, "timed out");
        }
        string output = stdout.Result;
        if (p.ExitCode != 0 && output.Length == 0) return (null, $"exit {p.ExitCode}: {stderr.Result.Trim()}");
        return (output, null);
    }

    /// <summary>The CLI's JSON envelope, then the JSON array in its result text.</summary>
    private static (List<Quote>? picks, string? cost, string? error) Parse(string output, IReadOnlyList<(Quote q, bool recent)> candidates)
    {
        try
        {
            using var env = JsonDocument.Parse(output);
            var root = env.RootElement;
            string? cost = root.TryGetProperty("total_cost_usd", out var c) ? c.ToString() : null;
            if (root.TryGetProperty("is_error", out var isErr) && isErr.ValueKind == JsonValueKind.True)
                return (null, cost, "error: " + (root.TryGetProperty("result", out var r0) ? r0.ToString() : "unknown"));
            string text = root.GetProperty("result").GetString() ?? "";
            int a = text.IndexOf('['), b = text.LastIndexOf(']');
            if (a < 0 || b < a) return (null, cost, "no JSON array in the reply");

            using var arr = JsonDocument.Parse(text[a..(b + 1)]);
            var picks = new List<Quote>();
            var used = new HashSet<int>();
            foreach (var item in arr.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("n", out var n) || !n.TryGetInt32(out int i) || i < 1 || i > candidates.Count || !used.Add(i)) continue;
                string say = item.TryGetProperty("say", out var s) ? (s.GetString() ?? "").Trim() : "";
                if (say.Length > 80) say = say[..79] + "…";
                var q = candidates[i - 1].q;
                picks.Add(q with { Text = say.Length > 0 ? $"{q.Text}\n{say}" : q.Text });
                if (picks.Count == MaxPicks) break;
            }
            return (picks, cost, picks.Count == 0 ? "nothing picked" : null);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return (null, null, "unreadable reply: " + e.Message);
        }
    }

    // ------------------------------------------------------------ files

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static State LoadState()
    {
        try
        {
            if (File.Exists(StatePath) && JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath), Json) is { Picks: not null } s)
                return s;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new State(DateTime.MinValue, new());
    }

    private static void SaveState(State s)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(s, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Log(DateTime now, string prompt, string? output, string? error, string? cost, List<Quote>? picks)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"===== {now:yyyy-MM-dd HH:mm:ss}  cost {cost ?? "?"} USD  {(error ?? "ok")}");
        sb.AppendLine(prompt);
        sb.AppendLine("----- picks");
        foreach (var q in picks ?? new()) sb.AppendLine($"[{q.Source}] {q.Text.Replace("\n", " ⏎ ")}");
        if (picks == null && output != null) sb.AppendLine(output);
        sb.AppendLine();
        try { File.AppendAllText(LogPath, sb.ToString()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
