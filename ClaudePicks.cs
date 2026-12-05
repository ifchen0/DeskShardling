using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DeskShardling;

/// <summary>
/// Lines for today, chosen by Claude: candidate quotes from the notes go to the Claude Code CLI with the
/// date, and back come the few that fit today, each with a short remark, plus a recent event or two on
/// the user's interests with the toy's own take on it. Runs rarely (when the user comes back to the
/// computer, or on request), in the background, isolated from the user's own Claude Code setup: its own
/// working folder, no user settings (so none of the user's hooks), no CLAUDE.md, no MCP servers, no saved
/// session, and WebSearch as the only tool.
///
/// The interests come from the user's Claude memory (global CLAUDE.md and the projects' MEMORY.md
/// indexes), boiled down about once a week to public topics plus a list of private terms (employer,
/// customers, codenames, people). Every web search passes through a hook in this folder's own settings
/// (<c>DeskShardling.exe --guard</c>) that blocks a query containing any private term and logs the rest.
/// </summary>
internal sealed class ClaudePicks
{
    private const string Model = "sonnet";
    private const int MaxNotes = 3, MaxNews = 2;
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(12);    // older picks no longer fit "today"
    private static readonly TimeSpan ProfileAge = TimeSpan.FromDays(7);   // how often interests are re-read
    private const string Budget = "0.5";                                   // USD cap per call

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShardling", "claude");
    private static string StatePath => Path.Combine(Folder, "picks.json");
    private static string ProfilePath => Path.Combine(Folder, "profile.json");
    private static string LogPath => Path.Combine(Folder, "log.txt");
    private static string GuardSettingsPath => Path.Combine(Folder, ".claude", "settings.json");

    private sealed record State(DateTime Asked, List<Quote> Picks);

    /// <summary>Public topics to look for news on, and terms that must never leave in a search.</summary>
    private sealed record Profile(DateTime Made, List<string> Interests, List<string> Never);

    private readonly object _lock = new();
    private State _state;
    private Task? _task;
    private bool _arrived;
    private string? _error;

    public ClaudePicks()
    {
        _state = Load<State>(StatePath) is { Picks: not null } s ? s : new State(DateTime.MinValue, new());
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
            var (picks, error) = Run(candidates, now);
            lock (_lock)
            {
                if (picks != null) _state = new State(now, picks);
                _error = error;
                _arrived = true;
                Save(StatePath, _state);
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
            Save(StatePath, _state);
            return q;
        }
    }

    // ------------------------------------------------------------ the request

    /// <summary>
    /// One synchronous round: the picks, or null and why not. Two separate calls, so what is private never
    /// meets the web: the notes call sees the candidate quotes but has no tools; the news call can search
    /// but sees only the date and the public interests (no notes, no memory). Without a profile (no Claude
    /// memory to read, or that step failed) there is no news call.
    /// </summary>
    public static (List<Quote>? picks, string? error) Run(IReadOnlyList<(Quote q, bool recent)> candidates, DateTime now)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var (notes, notesError) = Call("notes", NotesPrompt(candidates, now), "", candidates);
            List<Quote>? news = null;
            if (EnsureProfile(now) is { Interests.Count: > 0 } profile && WriteGuardSettings())
                (news, _) = Call("news", NewsPrompt(profile.Interests, now), "WebSearch", Array.Empty<(Quote, bool)>());

            // Notes first, a news take now and then, not all at once.
            var picks = new List<Quote>();
            for (int k = 0; k < Math.Max(notes?.Count ?? 0, news?.Count ?? 0); k++)
            {
                if (k < (notes?.Count ?? 0)) picks.Add(notes![k]);
                if (k < (news?.Count ?? 0)) picks.Add(news![k]);
            }
            return picks.Count > 0 ? (picks, null) : (null, notesError ?? "nothing picked");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log("picks  failed: " + e.Message, null, null);
            return (null, e.Message);
        }
    }

    /// <summary>One CLI call and its parsed picks, logged.</summary>
    private static (List<Quote>? picks, string? error) Call(string kind, string prompt, string tools, IReadOnlyList<(Quote q, bool recent)> candidates)
    {
        var (output, error) = Invoke(prompt, tools);
        List<Quote>? picks = null;
        string? cost = null;
        if (output != null) (picks, cost, error) = ParsePicks(output, candidates);
        Log($"{kind}  cost {cost ?? "?"} USD  {error ?? "ok"}", prompt,
            picks != null ? string.Join("\n", picks.Select(q => $"[{q.Source}] {q.Text.Replace("\n", " ⏎ ")}")) : output);
        return (picks, error);
    }

    private const string Style =
        "Dry and light, not cheesy; no emoji, no greetings; don't mention being an AI or a toy.";

    private static string Now(DateTime now) =>
        $"Now: {now.ToString("dddd yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} local time; region: {RegionName()}.";

    private static string NotesPrompt(IReadOnlyList<(Quote q, bool recent)> candidates, DateTime now)
    {
        var sb = new StringBuilder();
        sb.AppendLine("A tiny glass-cube desktop toy now and then says a line from its owner's own notes in a speech bubble. Pick today's lines.");
        sb.AppendLine();
        sb.AppendLine(Now(now));
        sb.AppendLine();
        sb.AppendLine($"Choose up to {MaxNotes} candidates below that fit today: the season, the day of the week, the time of day, a holiday " +
                      "or event around this date, or what the owner has been writing about lately (marked \"recent\": from notes edited in " +
                      "the last two weeks). Each reason may be used for one line only: if one line leans on the weekday, no other line may, " +
                      "and the same for the season, a holiday, and so on. A weak fit is worse than none: choose fewer if few fit.");
        sb.AppendLine("For each, write a short remark the toy adds after the quote: why it fits today, or a reaction to it. At most 25 CJK " +
                      "characters or 50 Latin characters, in the language of the quote; Chinese means Traditional Chinese as written in " +
                      "Taiwan. " + Style);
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

    private static string NewsPrompt(List<string> interests, DateTime now)
    {
        var sb = new StringBuilder();
        sb.AppendLine("A tiny glass-cube desktop toy now and then gives its own take on something that happened lately, in a speech bubble.");
        sb.AppendLine();
        sb.AppendLine(Now(now));
        sb.AppendLine();
        sb.AppendLine($"Search the web for things that happened in the last two weeks on these topics, and choose up to {MaxNews} its owner " +
                      "would find interesting:");
        foreach (var i in interests) sb.AppendLine($"- {i}");
        sb.AppendLine();
        sb.AppendLine("For each, give a very short headline (at most 30 CJK characters) and the toy's own opinion of it in one line (at most " +
                      "35 CJK characters): a stance, a doubt, a dry joke or a prediction; not a summary of the news. Skip news older than " +
                      "about a month. All in Traditional Chinese as written in Taiwan. " + Style);
        sb.AppendLine("Reply with JSON only, best first: [{\"news\": \"<headline>\", \"topic\": \"<topic, as listed>\", \"say\": \"<opinion>\"}]");
        return sb.ToString();
    }

    private static string RegionName()
    {
        try { return RegionInfo.CurrentRegion.EnglishName; }
        catch (ArgumentException) { return "unknown"; }
    }

    /// <summary>The CLI's JSON envelope, then the JSON array in its result text: quotes picked by number, and news takes.</summary>
    private static (List<Quote>? picks, string? cost, string? error) ParsePicks(string output, IReadOnlyList<(Quote q, bool recent)> candidates)
    {
        var (text, cost, error) = Result(output);
        if (text == null) return (null, cost, error);
        int a = text.IndexOf('['), b = text.LastIndexOf(']');
        if (a < 0 || b < a) return (null, cost, "no JSON array in the reply");
        try
        {
            using var arr = JsonDocument.Parse(text[a..(b + 1)]);
            var picks = new List<Quote>();
            var used = new HashSet<int>();
            int notes = 0, news = 0;
            foreach (var item in arr.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string say = Str(item, "say", 80);
                if (item.TryGetProperty("n", out var n) && n.TryGetInt32(out int i) && i >= 1 && i <= candidates.Count && used.Add(i))
                {
                    if (notes++ == MaxNotes) break;
                    var q = candidates[i - 1].q;
                    picks.Add(q with { Text = say.Length > 0 ? $"{q.Text}\n{say}" : q.Text });
                }
                else if (Str(item, "news", 60) is { Length: > 0 } headline && say.Length > 0)
                {
                    if (news++ == MaxNews) break;
                    string topic = Str(item, "topic", 40);
                    picks.Add(new Quote($"{headline}\n{say}", topic.Length > 0 ? topic : "news", DateTime.Now));
                }
            }
            return (picks, cost, picks.Count == 0 ? "nothing picked" : null);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return (null, cost, "unreadable reply: " + e.Message);
        }
    }

    private static string Str(JsonElement o, string name, int max)
    {
        string s = o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";
        return s.Length > max ? s[..(max - 1)] + "…" : s;
    }

    // ------------------------------------------------------------ interests and private terms

    /// <summary>The profile, re-read from the user's Claude memory when it is a week old; null if there is none.</summary>
    private static Profile? EnsureProfile(DateTime now)
    {
        var old = Load<Profile>(ProfilePath);
        if (old is { Interests: not null, Never: not null } && now - old.Made < ProfileAge) return old;

        string memory = ReadMemory();
        if (memory.Length == 0) return old;
        string prompt =
            "Below are a person's instructions and memory notes for their AI coding assistant. From them, produce:\n" +
            "1. \"interests\": 5 to 10 public topics this person would enjoy hearing recent news about (technologies, industry standards, " +
            "public vendors' products, games, hobbies), each phrased as a short generic web-search topic. Nothing tied to their employer, " +
            "customers, unreleased products or internal projects.\n" +
            "2. \"never\": every term that must never appear in a web search made on their behalf: the companies they work for or with, " +
            "customers, internal project names and codenames, product and platform codenames, internal tool and server names, people's " +
            "names and usernames, email addresses, internal host names. Be exhaustive; each term as it would be written, 3 characters or more.\n" +
            "Reply with JSON only: {\"interests\": [...], \"never\": [...]}\n\n" + memory;
        var (output, error) = Invoke(prompt, "");
        Profile? made = null;
        string? cost = null;
        if (output != null)
        {
            string? text;
            (text, cost, error) = Result(output);
            if (text != null)
            {
                int a = text.IndexOf('{'), b = text.LastIndexOf('}');
                try
                {
                    if (a >= 0 && b > a && JsonNode.Parse(text[a..(b + 1)]) is JsonObject o)
                    {
                        var never = Strings(o["never"]);
                        // The interests are what reaches the web: none may carry a private term.
                        made = new Profile(now, Strings(o["interests"]).Where(i => Mentions(i, never) == null).ToList(), never);
                    }
                    else error = "no JSON object in the reply";
                }
                catch (JsonException e) { error = "unreadable reply: " + e.Message; }
            }
        }
        Log($"profile  cost {cost ?? "?"} USD  {error ?? "ok"}", null,
            made != null ? $"interests: {string.Join(" | ", made.Interests)}\nnever: {string.Join(" | ", made.Never)}" : output);
        if (made == null) return old;
        Save(ProfilePath, made);
        return made;
    }

    private static List<string> Strings(JsonNode? n) =>
        n is JsonArray a
            ? a.Select(x => x is JsonValue v && v.TryGetValue(out string? s) ? s.Trim() : "").Where(s => s.Length >= 3).Distinct().ToList()
            : new();

    /// <summary>The user's Claude memory: the global CLAUDE.md and each project's MEMORY.md index.</summary>
    private static string ReadMemory()
    {
        var sb = new StringBuilder();
        void Add(string path)
        {
            try
            {
                if (File.Exists(path) && sb.Length < 60_000)
                    sb.AppendLine($"=== {Path.GetFileName(Path.GetDirectoryName(path))}/{Path.GetFileName(path)}").AppendLine(File.ReadAllText(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Add(Path.Combine(ClaudeHooks.ClaudeDir, "CLAUDE.md"));
        try
        {
            var projects = Path.Combine(ClaudeHooks.ClaudeDir, "projects");
            if (Directory.Exists(projects))
                foreach (var dir in Directory.EnumerateDirectories(projects))
                    Add(Path.Combine(dir, "memory", "MEMORY.md"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return sb.ToString();
    }

    /// <summary>
    /// This folder's own Claude Code settings: a PreToolUse hook on web searches running this exe with
    /// --guard. False if it couldn't be written (then nothing is searched).
    /// </summary>
    private static bool WriteGuardSettings()
    {
        if (Environment.ProcessPath is not { } exe) return false;
        var root = new JsonObject
        {
            ["hooks"] = new JsonObject
            {
                ["PreToolUse"] = new JsonArray(new JsonObject
                {
                    ["matcher"] = "WebSearch|WebFetch",
                    ["hooks"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "command",
                        ["command"] = exe,
                        ["args"] = new JsonArray("--guard"),
                        ["timeout"] = 10,
                    }),
                }),
            },
        };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(GuardSettingsPath)!);
            File.WriteAllText(GuardSettingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Run by the hook before each web search (<c>--guard</c>): exit 2 (blocked, the reason on stderr) when
    /// the query or URL holds a private term, or when there is no list to check against; log it either way.
    /// </summary>
    public static int Guard()
    {
        string input;
        try { input = Console.In.ReadToEnd(); }
        catch (IOException) { return 2; }
        string query = "";
        try
        {
            if (JsonNode.Parse(input)?["tool_input"] is JsonObject ti)
                query = (string?)ti["query"] ?? (string?)ti["url"] ?? ti.ToJsonString();
        }
        catch (JsonException) { }

        var never = Load<Profile>(ProfilePath)?.Never;
        string? hit = never == null ? null : Mentions(query, never);
        bool blocked = never == null || hit != null || query.Length == 0;
        Log($"search {(blocked ? "BLOCKED" : "ok")}: {query}", null, null);
        if (!blocked) return 0;
        Console.Error.WriteLine("Blocked: this search would reveal private information. Search only for public topics.");
        return 2;
    }

    /// <summary>
    /// The first private term in <paramref name="text"/>, case ignored, or null. Latin terms count only as
    /// whole words ("Ted" is not in "augmented"); others (CJK) anywhere.
    /// </summary>
    private static string? Mentions(string text, List<string> terms) =>
        terms.FirstOrDefault(t => t.Any(char.IsAsciiLetterOrDigit)
            ? Regex.IsMatch(text, $@"(?<![A-Za-z0-9]){Regex.Escape(t)}(?![A-Za-z0-9])", RegexOptions.IgnoreCase)
            : text.Contains(t, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------ the CLI

    /// <summary>Run the CLI with the prompt on stdin and only <paramref name="tools"/>; its JSON output, or why there is none.</summary>
    private static (string? output, string? error) Invoke(string prompt, string tools)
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
        var args = new List<string>
        {
            "-p", "--output-format", "json", "--model", Model, "--max-budget-usd", Budget,
            "--system-prompt", "You help a desktop toy decide what to say. Follow the requested output format exactly.",
            // Only this folder's settings (the guard hook): the user's own hooks, which would report this call, are not loaded.
            "--setting-sources", "project",
            // Nor any CLAUDE.md: they are the user's instructions for their own work, not for this.
            "--settings", "{\"claudeMdExcludes\":[\"**/CLAUDE.md\"]}",
            "--no-session-persistence", "--strict-mcp-config", "--tools", tools,
        };
        if (tools.Length > 0) args.AddRange(new[] { "--allowedTools", tools });
        foreach (var a in args) psi.ArgumentList.Add(a);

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

    /// <summary>The result text and cost from the CLI's JSON envelope, or why there is none.</summary>
    private static (string? text, string? cost, string? error) Result(string output)
    {
        try
        {
            using var env = JsonDocument.Parse(output);
            var root = env.RootElement;
            string? cost = root.TryGetProperty("total_cost_usd", out var c) ? c.ToString() : null;
            string text = root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() ?? "" : "";
            if (root.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True)
                return (null, cost, "error: " + (text.Length > 0 ? text : root.TryGetProperty("subtype", out var st) ? st.ToString() : "unknown"));
            return (text, cost, null);
        }
        catch (JsonException e)
        {
            return (null, null, "unreadable output: " + e.Message);
        }
    }

    // ------------------------------------------------------------ files

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static T? Load<T>(string path) where T : class
    {
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }

    private static void Save<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(path, JsonSerializer.Serialize(value, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Append to the log: a header line, then the prompt and the outcome when given.</summary>
    private static void Log(string header, string? prompt, string? outcome)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss}  {header}");
        if (prompt != null) sb.AppendLine(prompt);
        if (outcome != null) sb.AppendLine("-----").AppendLine(outcome);
        try
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(LogPath, sb.ToString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
