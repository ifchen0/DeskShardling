using System.IO;
using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace DeskShardling;

/// <summary>
/// A line to show: the text (a term and its meaning may span two lines), where it came from, and when
/// that note was last edited (default when unknown) and its path. Claude's picks also carry a key (the
/// quote's own text) so what was said can be told apart from what comes next. A line about the chat
/// window's own work carries that chat's session, to open it from the bubble; one saying a session waits on
/// the user carries where that session runs, to switch to it from the bubble. A happening read from the
/// user's Claude Code transcripts carries that transcript's path, for a chat begun from it to look into. A
/// built-in line that went by something real (the weather, an event-log entry) is Cited: its caption names
/// that source, and it can be carried on in the chat too.
/// </summary>
public sealed record Quote(string Text, string Source, DateTime Edited = default, string? Key = null, string? Note = null,
                           string? ChatSession = null, ClaudeTarget? Jump = null, string? Transcript = null, bool Cited = false);

/// <summary>Where a Claude Code session runs: its project folder's name, and the app it says it was started from.</summary>
public sealed record ClaudeTarget(string Project, string? Entrypoint);

/// <summary>
/// Short quotable lines pulled from a folder of Markdown notes, in any layout:
/// a heading with its first line (glossary style), list items, and single sentences of paragraphs.
/// Code, tables, tables of contents, HTML and front matter are skipped, Markdown syntax is stripped,
/// and only lines of a readable length are kept. Scanning runs in the background.
/// </summary>
public sealed partial class NoteQuotes
{
    private const int MaxFiles = 2000;
    private const long MaxFileBytes = 1_000_000;
    private const int MinWidth = 10, MaxWidth = 120;    // display width: CJK counts 2, others 1
    private static readonly TimeSpan RescanAfter = TimeSpan.FromMinutes(10);

    private List<Quote> _quotes = new();
    private readonly Queue<Quote> _recent = new();      // avoid repeating the last few
    private readonly Random _rng = new();
    private string? _folder;
    private string[] _exclude = Array.Empty<string>();
    private Task? _scan;
    private DateTime _scannedAt = DateTime.MinValue;
    private int _generation;                            // bumped when the source changes
    private bool _rescanPending;

    public int Count => Volatile.Read(ref _quotes).Count;

    public bool Scanning => _scan is { IsCompleted: false };

    /// <summary>
    /// Use <paramref name="folder"/> (null: none) with these exclude patterns. A change drops the old
    /// folder's lines at once and rescans; the same source again is a no-op.
    /// </summary>
    public void SetSource(string? folder, IEnumerable<string>? exclude)
    {
        var ex = exclude?.ToArray() ?? Array.Empty<string>();
        if (folder == _folder && ex.SequenceEqual(_exclude) && _generation > 0) return;
        _folder = folder;
        _exclude = ex;
        _generation++;
        Volatile.Write(ref _quotes, new List<Quote>());
        _recent.Clear();
        Rescan();
    }

    /// <summary>About once a second: finish a rescan that had to wait, and pick up edits to the notes now and then.</summary>
    public void RescanIfStale()
    {
        if (_rescanPending && !Scanning) Rescan();
        else if (_folder != null && DateTime.UtcNow - _scannedAt > RescanAfter) Rescan();
    }

    private void Rescan()
    {
        // One scan at a time; a request meanwhile runs as soon as the current one is done.
        if (Scanning) { _rescanPending = true; return; }
        _rescanPending = false;
        string? folder = _folder;
        var exclude = _exclude;
        int generation = _generation;
        _scannedAt = DateTime.UtcNow;
        _scan = Task.Run(() =>
        {
            var found = Scan(folder, exclude);
            // A scan of a folder the user has since moved away from is thrown away.
            if (generation == Volatile.Read(ref _generation)) Volatile.Write(ref _quotes, found);
            System.Diagnostics.Debug.WriteLine($"quotes: {found.Count} lines from {folder}");
        });
    }

    public Quote? Next()
    {
        var all = Volatile.Read(ref _quotes);
        if (all.Count == 0) return null;
        Quote q = all[_rng.Next(all.Count)];
        for (int tries = 0; tries < 8 && _recent.Contains(q); tries++) q = all[_rng.Next(all.Count)];
        _recent.Enqueue(q);
        while (_recent.Count > Math.Min(50, all.Count / 2)) _recent.Dequeue();
        return q;
    }

    /// <summary>
    /// A sample to choose today's lines from: up to <paramref name="recent"/> from notes edited in the last
    /// two weeks (one per note first, so a long new note doesn't fill them all), then random others. Only
    /// lines at least <paramref name="minWidth"/> wide: a bare term or a few words leave little to say.
    /// </summary>
    public List<(Quote q, bool recent)> Candidates(int recent, int total, int minWidth = 0)
    {
        var all = Volatile.Read(ref _quotes).Where(q => Width(q.Text) >= minWidth).ToList();
        var cutoff = DateTime.Now.AddDays(-14);
        var fresh = all.Where(q => q.Edited >= cutoff).OrderBy(_ => _rng.Next()).ToList();
        var chosen = fresh.GroupBy(q => q.Note ?? q.Source).Select(g => g.First()).Take(recent).ToList();
        foreach (var q in fresh)
        {
            if (chosen.Count >= recent) break;
            if (!chosen.Contains(q)) chosen.Add(q);
        }
        var list = chosen.Select(q => (q, true)).ToList();
        var taken = new HashSet<Quote>(chosen);
        foreach (var q in all.OrderBy(_ => _rng.Next()))
        {
            if (list.Count >= total) break;
            if (taken.Add(q)) list.Add((q, q.Edited >= cutoff));
        }
        return list;
    }

    // ------------------------------------------------------------ scanning

    /// <summary>Everything a folder would yield (for <c>--dump-quotes</c>, to check how someone's notes come out).</summary>
    public static List<Quote> ScanNow(string folder, IEnumerable<string> exclude) => Scan(folder, exclude.ToArray());

    private static List<Quote> Scan(string? folder, string[] exclude)
    {
        var list = new List<Quote>();
        if (folder == null || !Directory.Exists(folder)) return list;

        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MaxRecursionDepth = 8,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };
        int files = 0;
        foreach (var path in Directory.EnumerateFiles(folder, "*", opts))
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is not (".md" or ".markdown")) continue;
            if (Excluded(Path.GetRelativePath(folder, path), exclude)) continue;
            if (++files > MaxFiles) break;
            try
            {
                if (new FileInfo(path).Length > MaxFileBytes) continue;
                // UTF-8 by default; a byte order mark switches to UTF-16 / UTF-32.
                int first = list.Count;
                Extract(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path), File.GetLastWriteTime(path), list);
                for (int i = first; i < list.Count; i++) list[i] = list[i] with { Note = path };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Locked or vanished while scanning: skip it this time.
            }
        }
        return list;
    }

    private static bool Excluded(string relPath, string[] patterns)
    {
        string name = Path.GetFileName(relPath);
        foreach (var p in patterns)
        {
            var pat = p.Replace('/', '\\');
            if (FileSystemName.MatchesSimpleExpression(pat, relPath, ignoreCase: true) ||
                FileSystemName.MatchesSimpleExpression(pat, name, ignoreCase: true))
                return true;
        }
        return false;
    }

    /// <summary>
    /// What surrounds a quote in its note, for Claude to read the line by: the note's title, the whole
    /// heading it sits under (the caption's is cut short), and the sentences just before and after it under
    /// that heading. A lone line out of a debug report ("BIOS stops here.") left nothing to say but itself.
    /// Null for a line not from a note, or no longer in it.
    /// </summary>
    public static string? Context(Quote q)
    {
        if (q.Note == null) return null;
        string text;
        try { text = File.ReadAllText(q.Note); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        var trace = new List<(string s, string? section)>();
        Extract(text, "", default, new List<Quote>(), trace);
        string line = q.Text.Split('\n')[^1];       // a glossary quote is its heading, then this sentence
        int i = trace.FindIndex(t => t.s == line);
        if (i < 0) return null;
        string? section = trace[i].section;
        var parts = new List<string>();
        var title = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("# "));
        if (title != null && Clean(title.TrimStart('#')) is { Length: > 0 } t && t != section) parts.Add($"note title: {Shorten(t, 80)}");
        if (section != null) parts.Add($"section: {Shorten(section, 80)}");
        bool Near(int j) => j >= 0 && j < trace.Count && trace[j].section == section;
        var before = Enumerable.Range(i - 2, 2).Where(Near).Select(j => Shorten(trace[j].s, 100)).ToList();
        if (before.Count > 0) parts.Add("before: " + string.Join(" ", before));
        if (Near(i + 1)) parts.Add("after: " + Shorten(trace[i + 1].s, 100));
        return parts.Count > 0 ? string.Join(" | ", parts) : null;
    }

    /// <param name="trace">When given, every sentence in the note, quotable or not, with the heading it is under.</param>
    private static void Extract(string text, string file, DateTime edited, List<Quote> list, List<(string, string?)>? trace = null)
    {
        string? section = null;                         // nearest heading, for the caption
        string? term = null;                            // heading still waiting for its first paragraph
        bool inCode = false, inFront = false, inComment = false;
        var para = new System.Text.StringBuilder();     // lines of the current paragraph or list item
        bool hardBreak = false;                         // the previous line ended a line on purpose
        var lines = text.Split('\n');

        void Flush()
        {
            if (para.Length == 0) return;
            string body = Clean(para.ToString());
            para.Clear();
            if (body.Length == 0) return;
            if (trace != null) foreach (var s in Sentences(body)) trace.Add((s, section));

            if (term != null)
            {
                // Glossary style: the heading and the first sentence under it, as one quote.
                string first = Sentences(body).FirstOrDefault() ?? body;
                bool paired = Width(term) <= MaxWidth / 2 && Quotable(first);
                if (paired) list.Add(new Quote($"{term}\n{first}", file, edited));
                term = null;
                if (paired) return;
            }
            foreach (var sentence in Sentences(body)) Add(list, sentence, section == null ? file : $"{file} · {section}", edited);
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i].TrimEnd('\r');
            string t = raw.Trim();

            if (i == 0 && t == "---") { inFront = true; continue; }   // YAML front matter
            if (inFront) { if (t is "---" or "...") inFront = false; continue; }
            if (t.StartsWith("```") || t.StartsWith("~~~")) { Flush(); inCode = !inCode; continue; }
            if (inCode) continue;
            if (inComment) { if (t.Contains("-->")) inComment = false; continue; }
            if (t.StartsWith("<!--")) { Flush(); inComment = !t.Contains("-->"); continue; }
            if (t.Length == 0) { Flush(); continue; }

            if (t.StartsWith('#'))
            {
                Flush();
                if (term != null && TermLike(term)) Add(list, term, file, edited);  // a term with no explanation
                section = Clean(t.TrimStart('#'));
                term = section;
                continue;
            }
            if (t.StartsWith('|') || t.StartsWith('<') || Rule().IsMatch(t) || TocLine().IsMatch(t)) { Flush(); continue; }

            bool item = ListMarker().Match(t).Length > 0;
            // Indented code: four spaces or a tab, unless it is a list item or continues one.
            if (!item && para.Length == 0 && (raw.StartsWith("    ") || raw.StartsWith('\t'))) continue;

            // A list item, or a line after an intentional line break, starts a new unit;
            // other lines continue the paragraph (notes are often wrapped by hand).
            if (item || hardBreak) Flush();
            string piece = ListMarker().Replace(t, "");
            if (para.Length > 0) para.Append(NeedsSpace(para[^1], piece[0]) ? " " : "");
            para.Append(piece);
            hardBreak = raw.EndsWith("  ") || raw.EndsWith('\\');
        }
        Flush();
        if (term != null && TermLike(term)) Add(list, term, file, edited);
    }

    /// <summary>Joining wrapped lines: CJK text runs on without a space, other scripts get one.</summary>
    private static bool NeedsSpace(char a, char b) => Width(a.ToString()) == 1 && Width(b.ToString()) == 1;

    /// <summary>A complete, readable line of a size that fits the bubble.</summary>
    private static bool Quotable(string s)
    {
        int w = Width(s);
        // Ending on a colon, comma or list separator: a lead-in or a cut-off fragment.
        return w >= MinWidth && w <= MaxWidth && Readable(s) && Balanced(s) && !":：,，、;；".Contains(s[^1]);
    }

    /// <summary>Brackets all closed: a cut-off fragment usually isn't.</summary>
    private static bool Balanced(string s)
    {
        int round = 0, full = 0, square = 0;
        foreach (char c in s)
        {
            switch (c)
            {
                case '(': round++; break;
                case ')': round--; break;
                case '（': full++; break;
                case '）': full--; break;
                case '[': square++; break;
                case ']': square--; break;
            }
            if (round < 0 || full < 0 || square < 0) return false;
        }
        return round == 0 && full == 0 && square == 0;
    }

    private static void Add(List<Quote> list, string s, string source, DateTime edited)
    {
        if (Quotable(s)) list.Add(new Quote(s, Shorten(source, 40), edited));
    }

    /// <summary>"ACM - Authenticated Code Module", "TPM：Trusted Platform Module": a term worth showing alone.</summary>
    private static bool TermLike(string heading) =>
        heading.Contains(" - ") || heading.Contains('：') || heading.Contains(": ");

    private static IEnumerable<string> Sentences(string s) =>
        SentenceBreak().Split(s).Select(x => x.Trim()).Where(x => x.Length > 0);

    /// <summary>Mostly letters (any script), no stray replacement characters or URLs: prose, not code or data.</summary>
    private static bool Readable(string s)
    {
        if (s.Contains('�') || s.Contains("://")) return false;
        int letters = 0, other = 0;
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c)) continue;
            if (char.IsLetter(c)) letters++; else other++;
        }
        return letters >= 4 && letters >= 2 * other;
    }

    internal static int Width(string s)
    {
        int w = 0;
        foreach (char c in s) w += c >= 0x1100 && (c <= 0x115F || c >= 0x2E80) ? 2 : 1;
        return w;
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    /// <summary>Strip Markdown and HTML markup, and parenthesised citations of files or links.</summary>
    private static string Clean(string s)
    {
        s = Image().Replace(s, "");
        s = Link().Replace(s, "$1");
        s = RefLink().Replace(s, "$1");
        s = Html().Replace(s, "");
        s = Citation().Replace(s, "");
        s = Emphasis().Replace(s, "$2");
        s = s.Replace("`", "");
        s = Escape().Replace(s, "$1");
        s = Spaces().Replace(s, " ").Trim();
        return NumberPrefix().Replace(s, "");
    }

    [GeneratedRegex(@"^([-*_]\s*){3,}$")] private static partial Regex Rule();
    [GeneratedRegex(@"^([-*+]|\d+[.)])?\s*\[[^\]]*\]\([^)]*\)\s*(\(\d+\))?$")] private static partial Regex TocLine();
    [GeneratedRegex(@"^(>\s*)*([-*+]\s+(\[[ xX]\]\s+)?|\d+[.)]\s+)?")] private static partial Regex ListMarker();
    [GeneratedRegex(@"!\[[^\]]*\]\([^)]*\)")] private static partial Regex Image();
    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")] private static partial Regex Link();
    [GeneratedRegex(@"\[([^\]]+)\]\[[^\]]*\]")] private static partial Regex RefLink();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex Html();
    [GeneratedRegex(@"[（(][^（）()]*(\.pdf|\.md|\.docx?|\.xlsx?|\.pptx?|https?://|www\.)[^（）()]*[）)]", RegexOptions.IgnoreCase)]
    private static partial Regex Citation();
    // Not inside ASCII words (snake_case), but CJK text may touch the markers directly.
    [GeneratedRegex(@"(?<![A-Za-z0-9*_~])(\*\*|__|~~|\*|_)(\S(?:.*?\S)?)\1(?![A-Za-z0-9*_~])")] private static partial Regex Emphasis();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\\([\\`*_{}\[\]()#+\-.!|<>~])")] private static partial Regex Escape(); // Markdown escapes only; paths keep their backslashes
    [GeneratedRegex(@"^\d+(\.\d+)*\.?\s+")] private static partial Regex NumberPrefix();
    [GeneratedRegex(@"(?<=[。！？!?])|(?<=[.;；])\s+")] private static partial Regex SentenceBreak();
}
