using System.Text;
using System.Text.Json;

namespace DeskShardling;

/// <summary>
/// One thing for Claude to remark on: a note, or one Claude Code conversation. A request offers several, each
/// cut short, and gets one remark on each of those Claude chooses. Loose lines drawn from many notes gave too
/// little around any of them to say more than the line itself; a run of remarks on one source, on the other
/// hand, wore out soon: the same title each time, and minutes apart nobody follows a run anyway.
/// </summary>
internal sealed partial record RemarkSource(string Path, bool Chat, DateTime Edited)
{
    private const int MinChars = 1000;                  // less leaves nothing to follow
    private const int MaxChars = 2500;                  // sent of each: enough to tell what it is about and how it stands
    private const int ChatStart = 400;                  // of those, from a conversation's start (what was asked)
    private const long MaxNoteBytes = 150_000;          // a longer note is a running log or a glossary, not one matter
    private const int Offered = 8, OfferedNotes = 3;    // sources in one request; notes among them, while there are conversations enough
    private const int PerProject = 2;                   // conversations of one project in a request: the busiest would take every place
    private static readonly TimeSpan[] NoteWindows = { TimeSpan.FromDays(14), TimeSpan.FromDays(60) };
    private static readonly TimeSpan[] ChatWindows = { TimeSpan.FromDays(7), TimeSpan.FromDays(14) };

    /// <summary>Where it belongs: the conversations of one project together, the notes together.</summary>
    public string Group => Chat ? System.IO.Path.GetDirectoryName(Path)! : "";

    /// <summary>
    /// The sources for one request, with the text to send of each: at random, some notes (when
    /// <paramref name="folder"/> is given) and the rest conversations, from several projects. Older ones only
    /// when no recent one is left after those <paramref name="skip"/> names.
    /// </summary>
    public static List<(RemarkSource source, string text)> Offer(string? folder, IReadOnlyCollection<string> exclude, DateTime now, Func<string, bool> skip)
    {
        var notes = folder == null ? new() : Recent(Notes(folder, exclude), NoteWindows);
        var chats = Recent(Chats(), ChatWindows);
        var offer = new List<(RemarkSource, string)>();
        var perProject = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        Take(notes, OfferedNotes);
        Take(chats, Offered);
        Take(notes, Offered);                           // too few conversations: more notes
        return offer;

        void Take(Queue<RemarkSource> from, int upTo)
        {
            while (offer.Count < upTo && from.TryDequeue(out var s))
            {
                int had = perProject.GetValueOrDefault(s.Group);
                if (s.Chat && had >= PerProject || s.Read() is not { } text) continue;
                perProject[s.Group] = had + 1;
                offer.Add((s, text));
            }
        }

        Queue<RemarkSource> Recent(IEnumerable<RemarkSource> all, TimeSpan[] windows)
        {
            var left = all.Where(s => !skip(s.Path)).ToList();
            foreach (var w in windows)
                if (left.Where(s => now - s.Edited <= w).ToArray() is { Length: > 0 } found)
                {
                    Random.Shared.Shuffle(found);
                    return new(found);
                }
            return new();
        }
    }

    private static List<RemarkSource> Notes(string folder, IReadOnlyCollection<string> exclude)
    {
        try
        {
            return NoteQuotes.Files(folder, exclude).Select(p => new FileInfo(p))
                             .Where(f => f.Length is >= MinChars and <= MaxNoteBytes)
                             .Select(f => new RemarkSource(f.FullName, false, f.LastWriteTime)).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(); }
    }

    /// <summary>The user's own conversations: not the subagents' (in folders below), whose prompts Claude wrote.</summary>
    private static List<RemarkSource> Chats()
    {
        string? dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (string.IsNullOrEmpty(dir)) dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        try
        {
            return Directory.EnumerateDirectories(System.IO.Path.Combine(dir, "projects"))
                            .SelectMany(d => Directory.EnumerateFiles(d, "*.jsonl"))
                            .Select(p => new RemarkSource(p, true, File.GetLastWriteTime(p))).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(); }
    }

    /// <summary>
    /// The text to send, cut to <see cref="MaxChars"/>: a note from its start (what it is about), a
    /// conversation its first words (what was asked) and its end (what it came to). Null when there is too little of it or it can't be read.
    /// </summary>
    public string? Read()
    {
        try
        {
            string text = (Chat ? ReadChat() : File.ReadAllText(Path)).Trim();
            if (text.Length < MinChars) return null;
            return text.Length <= MaxChars ? text
                 : Chat ? text[..ChatStart] + "\n[...]\n" + text[^(MaxChars - ChatStart)..] : text[..MaxChars];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// A few lines in a row of <paramref name="text"/>, from about <paramref name="at"/> (0 to 1) of the way
    /// through, none very long, enough to fill the panel: there to show what is being looked at, not to be read.
    /// </summary>
    public static string? Excerpt(string text, double at)
    {
        var lines = text.Split('\n').Select(l => Marks().Replace(l, "").Trim())
                        .Where(l => NoteQuotes.Width(l) >= 16 && !l.StartsWith('|') && !l.StartsWith('<')).ToList();
        if (lines.Count == 0) return null;
        int from = Math.Clamp((int)(at * lines.Count), 0, Math.Max(0, lines.Count - ExcerptLines));
        return string.Join("\n", lines.Skip(from).Take(ExcerptLines).Select(l => Cut(l, ExcerptWidth)));
    }

    /// <summary><paramref name="s"/> cut to a display width (CJK counts 2).</summary>
    public static string Cut(string s, int width)
    {
        int w = 0;
        for (int i = 0; i < s.Length; i++)
            if ((w += NoteQuotes.Width(s[i].ToString())) > width) return s[..i].TrimEnd() + "…";
        return s;
    }

    private const int ExcerptLines = 9, ExcerptWidth = 80;      // width: CJK counts 2

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*(#+|[-*+>]|\d+[.)])\s+|\*\*|`|~~")]
    private static partial System.Text.RegularExpressions.Regex Marks();

    /// <summary>What the user and Claude said to each other, without the tool calls and their results.</summary>
    private string ReadChat()
    {
        var sb = new StringBuilder();
        using var reader = new StreamReader(new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        for (string? line; (line = reader.ReadLine()) != null;)
        {
            // Told apart by plain text first: the big lines (a file read, a command's output) are never parsed.
            if (line.Contains("\"tool_result\"", StringComparison.Ordinal)) continue;
            bool user = line.Contains("\"type\":\"user\"", StringComparison.Ordinal);
            if (!user && !(line.Contains("\"type\":\"assistant\"", StringComparison.Ordinal) &&
                           line.Contains("\"type\":\"text\"", StringComparison.Ordinal))) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (Str(root, "type") is not ("user" or "assistant") || True(root, "isMeta") || True(root, "isSidechain") ||
                    True(root, "isCompactSummary") || !root.TryGetProperty("message", out var msg) ||
                    msg.ValueKind != JsonValueKind.Object || !msg.TryGetProperty("content", out var content)) continue;
                string said = content.ValueKind switch
                {
                    JsonValueKind.String => content.GetString() ?? "",
                    // Blocks the client adds (an open file, a reminder) are tagged; what was typed isn't.
                    JsonValueKind.Array => string.Join("\n", content.EnumerateArray().Where(c => Str(c, "type") == "text")
                                                                    .Select(c => Str(c, "text")).Where(s => !s.TrimStart().StartsWith('<'))),
                    _ => "",
                };
                said = said.Trim();
                if (said.Length == 0 || said.StartsWith('<')) continue;
                sb.Append(Str(root, "type") == "user" ? "Owner: " : "Claude: ").Append(said).Append("\n\n");
            }
            catch (JsonException) { }
        }
        return sb.ToString();
    }

    private static string Str(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool True(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
