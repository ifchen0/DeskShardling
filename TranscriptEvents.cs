using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeskShardling;

/// <summary>
/// What happened to the user lately, read from their own Claude Code transcripts: what they asked Claude
/// to do, and the Teams messages, mail and meetings Claude read for them through the Microsoft 365
/// connector. Nothing is fetched: only what already went by in the user's own sessions, so it costs no
/// call and no token of its own. Claude Code keeps transcripts about a month; only the last few days
/// are read (up to two weeks when those hold too little). Nothing is copied from them but the lines Claude remarks on, kept with the remarks
/// (picks.json while waiting, history.json for a month once said, so they aren't remarked on again);
/// the log notes only how many went.
/// </summary>
internal static partial class TranscriptEvents
{
    // Looked back this far, the next only while fewer than MinHappenings not yet remarked on turn up
    // (a quiet week, a holiday): later ones stay preferred, and older news is read only when it's all there is.
    private static readonly TimeSpan[] Windows = { TimeSpan.FromDays(3), TimeSpan.FromDays(7), TimeSpan.FromDays(14) };
    private const int MinHappenings = 5;
    private const int MaxM365 = 10, MaxPrompts = 6;     // how many of each go into one sample
    private const int MinWidth = 16, MaxChars = 160;    // display width (CJK counts 2) / characters kept
    private const string M365 = "mcp__claude_ai_Microsoft_365__";

    /// <summary>
    /// The connector's tools that read what came to the user. Not file searches, nor what Claude sent or
    /// drafted for them: those aren't happenings to the user, and would pass for mail.
    /// </summary>
    private static readonly HashSet<string> Readers = new()
    {
        "outlook_email_search", "outlook_calendar_search", "chat_message_search", "teams_list_channel_messages", "read_resource",
    };

    private static string Root
    {
        get
        {
            string? dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrEmpty(dir)) dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            return Path.Combine(dir, "projects");
        }
    }

    /// <summary>
    /// A random sample of the last few days' happenings, each with when it happened (Edited) and what it is
    /// (Source), leaving out those <paramref name="skip"/> names (already remarked on). Looks further back
    /// only when too few are left.
    /// </summary>
    public static List<Quote> Sample(DateTime now, Func<Quote, bool>? skip = null)
    {
        List<Quote> m365 = new(), prompts = new();
        foreach (var window in Windows)
        {
            var (m, p) = Collect(now - window);
            m365 = m.Values.Where(q => skip?.Invoke(q) != true).ToList();
            prompts = p.Values.Where(q => skip?.Invoke(q) != true).ToList();
            if (m365.Count + prompts.Count >= MinHappenings) break;
        }
        var rng = new Random();
        return m365.OrderBy(_ => rng.Next()).Take(MaxM365)
                   .Concat(prompts.OrderBy(_ => rng.Next()).Take(MaxPrompts))
                   .OrderBy(q => q.Edited).ToList();
    }

    /// <summary>Every happening since <paramref name="since"/>: M365 items keyed by their uri or id, prompts by their text.</summary>
    private static (Dictionary<string, Quote> m365, Dictionary<string, Quote> prompts) Collect(DateTime since)
    {
        var m365 = new Dictionary<string, Quote>();
        var prompts = new Dictionary<string, Quote>();
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(Root, "*.jsonl", SearchOption.AllDirectories).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (m365, prompts); }
        foreach (var file in files)
        {
            try
            {
                if (File.GetLastWriteTime(file) < since) continue;
                // A subagent's prompts are written by Claude, not the user; its tool results still count.
                bool sub = file.Replace('\\', '/').Contains("/subagents/");
                ReadFile(file, since, sub, m365, prompts);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return (m365, prompts);
    }

    private static void ReadFile(string file, DateTime since, bool sub, Dictionary<string, Quote> m365, Dictionary<string, Quote> prompts)
    {
        var ids = new HashSet<string>();                // tool calls to the M365 connector, awaiting their results
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        for (string? line; (line = reader.ReadLine()) != null;)
        {
            // Told apart by plain text first: most lines (and the big ones, a file read or a command's output)
            // are none of these and are never parsed.
            bool calls = line.Contains("\"name\":\"" + M365, StringComparison.Ordinal);
            bool isResult = line.Contains("\"tool_result\"", StringComparison.Ordinal);
            bool result = ids.Count > 0 && isResult;
            bool user = !sub && !isResult && line.Contains("\"type\":\"user\"", StringComparison.Ordinal);
            if (!calls && !result && !user) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("message", out var msg) ||
                    msg.ValueKind != JsonValueKind.Object || !msg.TryGetProperty("content", out var content)) continue;
                DateTime at = root.TryGetProperty("timestamp", out var ts) && ts.ValueKind == JsonValueKind.String &&
                              DateTime.TryParse(ts.GetString(), out var t) ? t.ToLocalTime() : default;
                if (content.ValueKind == JsonValueKind.Array)
                    foreach (var c in content.EnumerateArray())
                    {
                        if (c.ValueKind != JsonValueKind.Object) continue;
                        string type = Str(c, "type");
                        if (type == "tool_use" && Str(c, "name") is var name && name.StartsWith(M365, StringComparison.Ordinal) &&
                            Readers.Contains(name[M365.Length..])) ids.Add(Str(c, "id"));
                        else if (type == "tool_result" && ids.Remove(Str(c, "tool_use_id")) && !Bool(c, "is_error"))
                            ReadResult(c, since, file, m365);
                    }
                if (user && at >= since && Prompt(root, content) is { } text)
                    prompts.TryAdd(text, new Quote(text, Project(root), at, Transcript: file));
            }
            catch (JsonException) { }
        }
    }

    // ------------------------------------------------------------ the user's own requests

    /// <summary>What the user typed, cleaned to one line; null for anything else that rides as a user turn.</summary>
    private static string? Prompt(JsonElement root, JsonElement content)
    {
        if (Str(root, "type") != "user" || Bool(root, "isMeta") || Bool(root, "isSidechain") || Bool(root, "isCompactSummary")) return null;
        var sb = new StringBuilder();
        if (content.ValueKind == JsonValueKind.String) sb.Append(content.GetString());
        else if (content.ValueKind == JsonValueKind.Array)
            foreach (var c in content.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object) continue;
                string type = Str(c, "type");
                if (type == "tool_result") return null;
                // Blocks the client adds (an open file, a selection, a reminder) are tagged; the user's text isn't.
                if (type == "text" && Str(c, "text") is { Length: > 0 } s && !s.TrimStart().StartsWith('<')) sb.Append(s).Append(' ');
            }
        string text = sb.ToString().Trim();
        if (text.Length == 0 || text.StartsWith('<') || text.StartsWith('[') || text.StartsWith("Caveat:", StringComparison.Ordinal)) return null;
        text = Clean(text);
        return NoteQuotes.Width(text) >= MinWidth ? text : null;
    }

    /// <summary>The project the session ran in: its folder's name.</summary>
    private static string Project(JsonElement root)
    {
        string cwd = Str(root, "cwd").TrimEnd('\\', '/');
        string name = cwd.Length > 0 ? Path.GetFileName(cwd) : "";
        return name.Length > 0 ? name : "Claude Code";
    }

    // ------------------------------------------------------------ what the connector read

    /// <summary>
    /// The objects in one result of the connector (it returns them one after another, not as one array):
    /// a Teams message, a mail or a meeting each, by its time, sender and text.
    /// </summary>
    private static void ReadResult(JsonElement block, DateTime since, string file, Dictionary<string, Quote> m365)
    {
        string text = block.TryGetProperty("content", out var cc) ? cc.ValueKind switch
        {
            JsonValueKind.String => cc.GetString() ?? "",
            JsonValueKind.Array => string.Concat(cc.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => Str(x, "text"))),
            _ => "",
        } : "";
        var bytes = Encoding.UTF8.GetBytes(text);
        int pos = 0;
        while (pos < bytes.Length)
        {
            while (pos < bytes.Length && bytes[pos] is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t' or (byte)',') pos++;
            if (pos >= bytes.Length || bytes[pos] != (byte)'{') break;
            var reader = new Utf8JsonReader(bytes.AsSpan(pos));
            JsonDocument doc;
            try { doc = JsonDocument.ParseValue(ref reader); }
            catch (JsonException) { break; }
            pos += (int)reader.BytesConsumed;
            using (doc)
                if (Item(doc.RootElement) is { } item && item.at >= since)
                    m365.TryAdd(item.key, new Quote(item.text, item.kind, item.at, Transcript: file));
        }
    }

    private static (string key, string kind, DateTime at, string text)? Item(JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object) return null;
        string mt = Str(o, "messageType");
        if (mt.Length > 0 && mt != "message") return null;          // a system event in a chat
        string key = Str(o, "uri") is { Length: > 0 } u ? u : Str(o, "id");
        string when = Str(o, "receivedDateTime") is { Length: > 0 } r ? r : Str(o, "createdDateTime");
        if (key.Length == 0 || !DateTime.TryParse(when, out var at)) return null;
        // Known shapes only: anything else read_resource returns (a file, an attachment) is no happening.
        string? kind = o.TryGetProperty("organizer", out _) ? "Calendar"
                     : o.TryGetProperty("chatId", out _) || key.StartsWith("teams:", StringComparison.Ordinal) || mt.Length > 0 ? "Teams"
                     : o.TryGetProperty("receivedDateTime", out _) && o.TryGetProperty("subject", out _) ? "Outlook"
                     : null;
        if (kind == null) return null;
        string from = Str(o, "senderName") is { Length: > 0 } sn ? sn
                    : o.TryGetProperty("from", out var f) ? f.ValueKind == JsonValueKind.String ? f.GetString() ?? "" : Str(f, "displayName")
                    : o.TryGetProperty("sender", out var s) ? s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : Str(s, "name")
                    : o.TryGetProperty("organizer", out var org) ? Str(org, "name") : "";
        string subject = Str(o, "subject");
        string body = Str(o, "summary") is { Length: > 0 } sm ? sm
                    : Str(o, "bodyPreview") is { Length: > 0 } bp ? bp
                    : o.TryGetProperty("body", out var b) ? Str(b, "content") : "";
        if (ForwardHeader().IsMatch(body)) body = "";               // a forward's preview is only its header lines
        string text = Clean(subject.Length > 0 && body.Length > 0 && !body.StartsWith(subject, StringComparison.Ordinal) ? $"{subject} — {body}" : subject + body);
        if (NoteQuotes.Width(text) < MinWidth) return null;
        return (key, kind, at.ToLocalTime(), from.Length > 0 ? $"{from.Trim()}: {text}" : text);
    }

    // ------------------------------------------------------------ helpers

    /// <summary>Tags and entities out, whitespace to single spaces, cut to <see cref="MaxChars"/>.</summary>
    private static string Clean(string s)
    {
        s = WebUtility.HtmlDecode(Tags().Replace(s, " "));
        s = Spaces().Replace(s, " ").Trim();
        return s.Length <= MaxChars ? s : s[..(MaxChars - 1)] + "…";
    }

    [GeneratedRegex("<[^>]{1,200}>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"^\s*(寄件者|From|发件人)\s*[:：]", RegexOptions.IgnoreCase)]
    private static partial Regex ForwardHeader();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Str(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Bool(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
