using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeskShardling;

/// <summary>
/// Remarks on the user's notes, by Claude: a sample of candidate quotes goes to the Claude Code CLI, and
/// back come remarks on some of them, each one of the toy's own, from a few words to a few lines, in one of many forms (a dry
/// jab, a news flash, a star review, the thing speaking for itself...) that brings the quote up itself, at
/// most quoting a short piece of it; the bubble shows that line alone. Many light, varied remarks rather
/// than a few polished ones: the bubble is glanced at in passing, and what wears it out is sameness. Runs rarely (when the user
/// comes back to the computer, when the stock runs out), in the background, isolated from the user's own
/// Claude Code setup: its own working folder whose settings are the only ones loaded (so none of the
/// user's hooks, and no CLAUDE.md), no tools, no MCP servers, no saved session. Nothing but the notes
/// sample and a sample of the last few days' happenings from the user's own transcripts
/// (<see cref="TranscriptEvents"/>) goes out, and nothing comes back but the remarks.
/// </summary>
internal sealed partial class ClaudePicks
{
    private const string Model = "sonnet";
    private const int MaxPicks = 10;
    private const int MaxPerForm = 2;                                     // remarks of one form in a batch
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(12);    // a stock this old is dropped
    private const string Budget = "0.2";                                   // USD cap per call (one costs about 0.02)
    private const long LogMax = 1_000_000, LogKeep = 500_000;              // bytes: past the first, trim to the second

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShardling", "claude");
    private static string StatePath => Path.Combine(Folder, "picks.json");
    private static string LogPath => Path.Combine(Folder, "log.txt");
    private static string SettingsPath => Path.Combine(Folder, ".claude", "settings.json");

    /// <summary>
    /// Picks from the last request that brought any (<see cref="Asked"/>), when one was last tried, and
    /// whether that try failed (or never finished).
    /// </summary>
    private sealed record State(DateTime Asked, List<Quote> Picks, DateTime Tried = default, bool Failed = false);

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

    /// <summary>When a request was last started, whether or not it brought anything.</summary>
    public DateTime LastTried { get { lock (_lock) return _state.Tried; } }

    /// <summary>The last request failed (a usage limit, say): worth trying again sooner.</summary>
    public bool LastFailed { get { lock (_lock) return _state.Failed; } }

    public bool Asking => _task is { IsCompleted: false };

    /// <summary>Ask in the background. Ignored while a request is already running.</summary>
    public void Ask(IReadOnlyList<(Quote q, bool recent)> candidates)
    {
        if (Asking) return;
        var now = DateTime.Now;
        lock (_lock)
        {
            // Counted as failed until it ends well: a request cut off by the toy closing is retried soon.
            _state = _state with { Tried = now, Failed = true };
            Save(StatePath, _state);
        }
        _task = Task.Run(() =>
        {
            List<Quote>? picks;
            string? error;
            // Whatever happens, the request must end with an arrival: the thinking dots wait for one.
            try { (picks, error) = Run(candidates, now); }
            catch (Exception e)
            {
                picks = null;
                error = "failed: " + e.Message;
                Log("picks  " + error, null, e.ToString());
            }
            lock (_lock)
            {
                // A failed request leaves the earlier picks as they were, still aging from when they came.
                _state = picks != null ? new State(now, picks, now) : _state with { Failed = true };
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

    /// <summary>Picks still to be said.</summary>
    public bool HasPending => Peek() != null;

    private string? _notesFolder;

    /// <summary>
    /// The notes folder picks may quote from; null while quotes from the notes are off. Picks quoting a
    /// note anywhere else (quotes turned off, or the folder changed, since they were asked for) are
    /// dropped before anything is said.
    /// </summary>
    public string? NotesFolder
    {
        set { lock (_lock) _notesFolder = value; }
    }

    /// <summary>The next pick to say, left in place until <see cref="Commit"/>; null if none.</summary>
    public Quote? Peek()
    {
        lock (_lock)
        {
            if (_state.Picks.RemoveAll(q => q.Note != null && !InFolder(q.Note, _notesFolder)) > 0) Save(StatePath, _state);
            return _state.Picks.Count == 0 || DateTime.Now - _state.Asked > KeepFor ? null : _state.Picks[0];
        }
    }

    /// <summary>Whether <paramref name="path"/> is inside <paramref name="folder"/> (as the notes scan builds the paths).</summary>
    private static bool InFolder(string path, string? folder)
    {
        if (folder == null) return false;
        string f = folder.TrimEnd('\\', '/');
        return path.Length > f.Length && path.StartsWith(f, StringComparison.OrdinalIgnoreCase) && path[f.Length] is '\\' or '/';
    }

    /// <summary><paramref name="q"/> (from <see cref="Peek"/>) was shown: drop it and remember it was said.</summary>
    public void Commit(Quote q)
    {
        lock (_lock)
        {
            if (_state.Picks.Count == 0 || !ReferenceEquals(_state.Picks[0], q)) return;
            _state.Picks.RemoveAt(0);
            Save(StatePath, _state);
        }
        RecordSaid(q);
    }

    // ------------------------------------------------------------ the request

    /// <summary>One synchronous round: the picks, or null and why not.</summary>
    public static (List<Quote>? picks, string? error) Run(IReadOnlyList<(Quote q, bool recent)> candidates, DateTime now)
    {
        try
        {
            // The folder's settings keep the user's CLAUDE.md and hooks out of every call: no call without them.
            if (!WriteSettings()) return Fail("couldn't write the settings for the Claude call");

            var history = LoadHistory();
            var saidKeys = history.Said.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Quotes said lately sit out for a while, and so do happenings already remarked on.
            candidates = candidates.Where(c => !saidKeys.Contains(c.q.Text)).ToList();
            var events = TranscriptEvents.Sample(now, q => saidKeys.Contains(q.Text));
            int notes = candidates.Count;
            candidates = candidates.Concat(events.Select(q => (q, true))).ToList();
            if (candidates.Count == 0) return Fail("no quotes to pick from");

            string prompt = Prompt(candidates, notes, history.Said, now);
            var (output, error) = Invoke(prompt);
            List<Quote>? picks = null;
            List<string> forms = new(), dropped = new();
            string? cost = null;
            if (output != null) (picks, forms, cost, error) = ParsePicks(output, candidates, dropped);
            // The happenings (mail, messages, the user's own requests) stay out of the log: only how many went.
            int cut = prompt.IndexOf("\nHappenings (", StringComparison.Ordinal);
            string logged = cut < 0 ? prompt : prompt[..cut] + $"\n({candidates.Count - notes} happenings, not logged)\n";
            Log($"remarks  cost {cost ?? "?"} USD  {error ?? "ok"}", logged,
                picks != null ? string.Join("\n", picks.Select((q, i) => (q.Note == null && q.Transcript != null
                                    ? $"[{q.Source}] (happening)" : $"[{q.Source}] {q.Key?.Replace("\n", " ⏎ ")}") +
                                    $"\n    → ({forms[i]}) {q.Text}"))
                                  + string.Concat(dropped.Select(d => "\ndropped, restates its line: " + d))
                              : output);
            return (picks, error);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return Fail(e.Message);
        }

        static (List<Quote>?, string?) Fail(string why)
        {
            Log("picks  failed: " + why, null, null);
            return (null, why);
        }
    }

    /// <summary>
    /// The request: a remark on each of several lines, in many forms and few of any one. Forms whose frame
    /// is known at a glance (a news tag, a star rating) are preferred, so the joke lands on a skim and
    /// without knowing the jargon. It sees nothing about the owner: remarks leaning on a portrait kept
    /// coming back to the same few facts.
    /// </summary>
    private static string Prompt(IReadOnlyList<(Quote q, bool recent)> candidates, int notes, List<Said> said, DateTime now)
    {
        bool events = candidates.Count > notes;
        var sb = new StringBuilder();
        sb.AppendLine("Below are lines from the owner's own notes" +
                      (events ? ", then things that happened to the owner in the last few days: Teams messages, mail and meetings " +
                                "they read, and what they asked Claude Code to do" : "") +
                      ". A tiny glass-cube desktop toy now and then says something of its own about one of them in a speech " +
                      "bubble, glanced at in passing. The line itself is not shown, only where it came from (a note's file name, " +
                      "Teams, Outlook, a project) above the bubble. Many light, varied remarks beat a few polished ones; what " +
                      "wears it out is sameness.");
        sb.AppendLine();
        sb.AppendLine($"Choose {MaxPicks} lines (fewer only if few lines leave anything to say) and write one remark on each, in one of " +
                      $"these forms, at most {MaxPerForm} of any one, picking for each line a form that suits it:");
        sb.AppendLine("- jab: a dry, teasing jab at the line: its jargon, its obviousness, the pain it hints at;");
        sb.AppendLine("- aside: a lesser-known fact or practical catch it brings to mind (only facts you are sure of);");
        sb.AppendLine("- mutter: what a coworker reading over the shoulder would mutter: a doubt, a question, a groan;");
        sb.AppendLine("- news: a breaking-news flash, opening with a tag like 【快訊】 or \"BREAKING:\";");
        sb.AppendLine("- ad: an advertising slogan selling the thing in the line;");
        sb.AppendLine("- commit: a commit message (\"fix: ...\", \"feat: ...\");");
        sb.AppendLine("- forecast: a weather forecast or a daily horoscope;");
        sb.AppendLine("- notice: an official notice or a warning sticker;");
        sb.AppendLine("- review: a product review opening with a star rating like ★★☆☆☆;");
        sb.AppendLine("- trailer: a movie-trailer line;");
        sb.AppendLine("- wanted: a lost-and-found or missing-person notice;");
        sb.AppendLine("- advice: an advice column: a reader's short question and the answer;");
        sb.AppendLine("- poem: a three-line short poem, the lines joined by \" / \";");
        sb.AppendLine("- voice: the thing in the line speaking for itself, in the first person;");
        sb.AppendLine("- toy: the toy's own first-person reaction, as a little glass cube on a desk;");
        sb.AppendLine("- bet: a bet or a prediction about how it turns out;");
        sb.AppendLine("- parody: a saying or film, game or ad line that speakers of the remark's language know in that language " +
                      "(for Chinese: a chengyu, a common saying, a Chinese-language film or ad line), reworded to be about the line; " +
                      "if none fits, use another form.");
        sb.AppendLine();
        sb.AppendLine("Readable at a glance, by someone who hasn't seen the note for weeks:");
        sb.AppendLine("- Name the line's subject outright (such as \"padding\" or \"PERST#\"), mostly in your own words; a metaphor " +
                      "may only sit beside it. When the length can't hold both the meaning and the joke, keep the meaning: a plain " +
                      "remark that is understood beats a clever riddle. No puns on technical terms.");
        sb.AppendLine("- Prefer frames recognised at once (a news tag, a star rating, \"Wanted:\", \"Today's forecast:\").");
        sb.AppendLine($"- Write in {Language.Name}, whatever the language of the line, as a native speaker would, frames " +
                      "included. Never carry over an idiom, quote or stock phrase from another language word for word (an English " +
                      "trailer's \"This summer...\", \"no smoke\" for a smoke test): it reads as nonsense.");
        var (unit, brief, midLo, midHi, most) = Language.Lengths;
        sb.AppendLine("- Let each remark be as long as the line gives it something to say, so that the batch reads like someone " +
                      "talking, not reciting lines of one length. Mix them: about three brief reactions of at most " +
                      $"{brief} {unit}, which may be a fragment rather than a full sentence (a groan, a short question, the term " +
                      $"and a sigh); about four of {midLo} to {midHi}; about three longer ones, at most {most}, for the forms " +
                      "that need room (advice, poem, news, review) or a line with real substance to it. Never pad a remark to " +
                      "reach a length.");
        sb.AppendLine();
        sb.AppendLine("True to the line:");
        sb.AppendLine("- Quote a short piece in quotation marks (「」 in Chinese or Japanese) only when its exact wording is the point, " +
                      "in at most a third of the remarks, copied exactly and left in its language. Whatever else is said about the " +
                      "line must be true to it. A remark that only restates the line, with nothing of its own, is weak.");
        sb.AppendLine("- A line may come with its context: the note's title, the heading it is under, the sentences around it. " +
                      "Read the line by it (what problem, which part, why), but remark on the line itself; the context is not " +
                      "shown either. Skip a line that leaves nothing to say rather than restate it.");
        sb.AppendLine("- Beyond these lines you know nothing about the owner: don't guess at their life or mood, and don't tease how " +
                      "they wrote their notes more than once. Lines marked \"recent\" come from notes edited in the last two weeks: " +
                      "favour them a little.");
        if (events)
            sb.AppendLine("- Happenings are what is going on now: take about a third of the remarks from them when they leave something " +
                          "to say, skipping the routine ones (a bare \"ok\", a meeting notice). Remark on the matter, as of when the " +
                          "time shows (a week-old one is old news, not today's); never name the sender or anyone else in it.");
        sb.AppendLine("- No emoji, no greetings; never mention being an AI. Others may see the screen: name no person, company or " +
                      "customer the line doesn't already name, and never make a named person the butt of a joke or a mock headline.");
        var lately = said.Where(s => now - s.At < SaidContext).OrderByDescending(s => s.At).Take(20).ToList();
        if (lately.Count > 0)
            sb.AppendLine("What the toy said lately is listed at the end: don't repeat a remark, a joke or an angle from it.");
        sb.AppendLine("Reply with JSON only: [{\"n\": <line number>, \"form\": \"<form name>\", \"say\": \"<remark>\"}]");
        sb.AppendLine();
        sb.AppendLine("Lines:");
        for (int i = 0; i < notes; i++)
        {
            var (q, recent) = candidates[i];
            sb.AppendLine($"{i + 1}. {(recent ? "[recent] " : "")}({q.Source}) {q.Text.Replace('\n', ' ')}");
            if (NoteQuotes.Context(q) is { } context) sb.AppendLine($"   context: {context}");
        }
        if (events)
        {
            sb.AppendLine();
            sb.AppendLine($"Happenings (now: {now:ddd MM-dd HH:mm}):");
            for (int i = notes; i < candidates.Count; i++)
            {
                var q = candidates[i].q;
                sb.AppendLine($"{i + 1}. [{q.Edited:ddd MM-dd HH:mm}] ({q.Source}) {q.Text.Replace('\n', ' ')}");
            }
        }
        if (lately.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Said lately:");
            foreach (var s in lately) sb.AppendLine($"- {s.At:MM-dd} {s.Text.Replace('\n', ' ')}");
        }
        return sb.ToString();
    }

    /// <summary>
    /// The CLI's JSON envelope, then the JSON array in its result text: each pick its remark alone, keyed by
    /// the quote, with the form it was written in (for the log). Past <see cref="MaxPerForm"/> of one form,
    /// the rest of that form are dropped, and so is a remark that only restates its line (to
    /// <paramref name="dropped"/>, for the log).
    /// </summary>
    private static (List<Quote>? picks, List<string> forms, string? cost, string? error) ParsePicks(string output, IReadOnlyList<(Quote q, bool recent)> candidates,
                                                                                                  List<string> dropped)
    {
        var forms = new List<string>();
        var (text, cost, error) = Result(output);
        if (text == null) return (null, forms, cost, error);
        try
        {
            using var arr = FirstArray(text) ?? FirstArray(StrayQuote().Replace(text, "\"}"));
            if (arr == null) return (null, forms, cost, "no JSON array in the reply");
            var picks = new List<Quote>();
            var used = new HashSet<int>();
            var perForm = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in arr.RootElement.EnumerateArray())
            {
                if (picks.Count == MaxPicks) break;
                if (item.ValueKind != JsonValueKind.Object) continue;
                string say = Str(item, "say", 300);
                if (Language.Traditional) say = Traditional(say);
                if (say.Length == 0 || !item.TryGetProperty("n", out var n) || !n.TryGetInt32(out int i) || i < 1 || i > candidates.Count || !used.Add(i))
                    continue;
                string form = Str(item, "form", 20);
                var q = candidates[i - 1].q;
                if (Restates(say, q.Text)) { dropped.Add($"[{q.Source}] ({form}) {say}"); continue; }
                int count = perForm.GetValueOrDefault(form);
                if (count >= MaxPerForm) continue;
                perForm[form] = count + 1;
                picks.Add(q with { Text = say, Key = q.Text });
                forms.Add(form.Length > 0 ? form : "?");
            }
            return (picks, forms, cost, picks.Count == 0 ? "nothing picked" : null);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return (null, forms, cost, "unreadable reply: " + e.Message);
        }
    }

    /// <summary>
    /// The language the remarks are written in: Windows' display language, not the notes', which are often
    /// mixed (an English term explained in Chinese) and would mix the remarks too. Traditional for
    /// Taiwan, Hong Kong and Macau. Lengths are a mix (brief, middle, longest): one cap for all made every
    /// remark land just under it and the bubble read like recited lines; at 25 CJK characters it also all
    /// but dropped the forms that need room (poem, advice). Other scripts get about 2.5 times the count.
    /// </summary>
    private static readonly (string Name, (string Unit, int Brief, int MidLo, int MidHi, int Most) Lengths, bool Traditional) Language =
        PickLanguage(CultureInfo.CurrentUICulture);

    private static (string, (string, int, int, int, int), bool) PickLanguage(CultureInfo ui)
    {
        var cjkLength = ("characters (full-width punctuation counts)", 12, 20, 35, 60);
        var lang = ui.IsNeutralCulture || ui.Parent == CultureInfo.InvariantCulture ? ui : ui.Parent;
        string name = lang == CultureInfo.InvariantCulture ? "English" : lang.EnglishName;
        switch (ui.TwoLetterISOLanguageName)
        {
            case "zh":
                string n = ui.Name;
                bool hant = n.Contains("Hant") || n.EndsWith("-TW") || n.EndsWith("-HK") || n.EndsWith("-MO");
                if (!hant) return ("Simplified Chinese as written in mainland China", cjkLength, false);
                return (n.EndsWith("-HK") || n.EndsWith("-MO") ? "Traditional Chinese as written in Hong Kong"
                                                               : "Traditional Chinese as written in Taiwan", cjkLength, true);
            case "ja":
            case "ko":
                return (name, cjkLength, false);
            default:
                return (name, ("characters", 30, 50, 90, 150), false);
        }
    }

    /// <summary>
    /// The remark in Traditional characters: the model asked for them still lets a Simplified one slip
    /// in now and then. Windows maps character by character, which is enough for a one-line remark;
    /// the text is kept as it is if the mapping fails. <see cref="AlsoTraditional"/> are left alone.
    /// </summary>
    private static string Traditional(string text)
    {
        if (text.Length == 0) return text;
        var buf = new char[text.Length * 2];
        int n = LCMapStringEx("zh-TW", LCMAP_TRADITIONAL_CHINESE, text, text.Length, buf, buf.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (n <= 0) return text;
        if (n == text.Length)                           // one for one, so the places match
            for (int i = 0; i < n; i++)
                if (AlsoTraditional.Contains(text[i])) buf[i] = text[i];
        return new string(buf, 0, n);
    }

    // Simplified forms that are also everyday characters in Taiwan, which the mapping would turn into
    // another word or an unusual spelling (不准 into 不準, 症狀 into 癥狀, 平台 into 平臺).
    private const string AlsoTraditional = "准台症划凶岩佣痴杆朴";

    private const uint LCMAP_TRADITIONAL_CHINESE = 0x04000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int LCMapStringEx(string locale, uint flags, string src, int srcLen, [Out] char[] dest, int destLen,
                                            IntPtr version, IntPtr reserved, IntPtr param);

    /// <summary>
    /// A slip the model makes now and then, always in the first remark: <c>"say":"...","}</c>, which made the
    /// whole reply unreadable. Mended only in a reply that can't be read as it is.
    /// </summary>
    [System.Text.RegularExpressions.GeneratedRegex("\",\\s*\"\\s*\\}")]
    private static partial System.Text.RegularExpressions.Regex StrayQuote();

    /// <summary>
    /// The first JSON array of objects in a reply, read from a '[' to where the array ends: text around it
    /// (a code fence, a remark after it, a bracket in a sentence before it, even one that is valid JSON
    /// like "[2]") is ignored. Failing that, an empty array (the answer "nothing"); null if neither.
    /// </summary>
    private static JsonDocument? FirstArray(string text)
    {
        JsonDocument? empty = null;
        for (int a = text.IndexOf('['); a >= 0; a = text.IndexOf('[', a + 1))
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text[a..]), new JsonReaderOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            JsonDocument doc;
            try { doc = JsonDocument.ParseValue(ref reader); }
            catch (JsonException) { continue; }     // not an array that starts here: try the next '['
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.Object))
            {
                empty?.Dispose();
                return doc;
            }
            if (empty == null && root.ValueKind == JsonValueKind.Array && root.GetArrayLength() == 0) empty = doc;
            else doc.Dispose();
        }
        return empty;
    }

    private const double RestateShare = 0.7;

    /// <summary>
    /// Whether a remark mostly repeats its line: at least <see cref="RestateShare"/> of its two-character
    /// runs (letters and digits only, case ignored) are found in the line too. In past rounds those at 0.75
    /// and up were all the line reworded ("BIOS 收手啦。" on "屬於 CPLD / 背板範圍，BIOS 收手。"), under 0.7
    /// mostly had something of their own. A remark too short to judge is kept.
    /// </summary>
    internal static bool Restates(string remark, string line)
    {
        static string Bare(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        string r = Bare(remark), l = Bare(line);
        if (r.Length < 3) return false;
        var runs = new HashSet<string>();
        for (int i = 0; i + 1 < l.Length; i++) runs.Add(l.Substring(i, 2));
        int hit = 0;
        for (int i = 0; i + 1 < r.Length; i++) if (runs.Contains(r.Substring(i, 2))) hit++;
        return hit >= RestateShare * (r.Length - 1);
    }

    private static string Str(JsonElement o, string name, int max)
    {
        string s = o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";
        return s.Length > max ? s[..(max - 1)] + "…" : s;
    }

    // ------------------------------------------------------------ what was said

    /// <summary>Something the toy said: the quote's original text as the key, and the whole bubble.</summary>
    private sealed record Said(DateTime At, string Key, string Text);

    /// <summary>What it said lately.</summary>
    private sealed record History(List<Said> Said);

    private static readonly TimeSpan SaidKeep = TimeSpan.FromDays(30);     // said things sit out this long
    private static readonly TimeSpan SaidContext = TimeSpan.FromDays(14);  // and are shown to Claude this long
    private static readonly object HistoryLock = new();
    private static string HistoryPath => Path.Combine(Folder, "history.json");

    private static History LoadHistory()
    {
        lock (HistoryLock)
        {
            var h = Load<History>(HistoryPath);
            var cutoff = DateTime.Now - SaidKeep;
            return new History(h?.Said?.Where(s => s.At > cutoff && s.Key != null).ToList() ?? new());
        }
    }

    private static void SaveHistory(History h)
    {
        lock (HistoryLock) Save(HistoryPath, h);
    }

    private static void RecordSaid(Quote q)
    {
        if (q.Key == null) return;
        lock (HistoryLock)
        {
            var h = LoadHistory();
            h.Said.Add(new Said(DateTime.Now, q.Key, q.Text));
            SaveHistory(h);
        }
    }

    // ------------------------------------------------------------ the CLI

    /// <summary>
    /// This folder's own Claude Code settings, the only ones the call loads: every CLAUDE.md excluded (and
    /// with them, any hook an earlier version put here). False if they couldn't be written.
    /// </summary>
    private static bool WriteSettings()
    {
        var root = new JsonObject { ["claudeMdExcludes"] = new JsonArray("**/CLAUDE.md") };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static readonly Lazy<string?> Cli = new(FindCli);

    /// <summary>Whether the Claude Code CLI is on the PATH.</summary>
    public static bool CliAvailable => Cli.Value != null;

    /// <summary>Where the CLI is, or null.</summary>
    public static string? CliPath => Cli.Value;

    /// <summary>claude.exe (native install) or, failing that, claude.cmd (npm) on the PATH.</summary>
    private static string? FindCli()
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var name in new[] { "claude.exe", "claude.cmd" })
            foreach (var dir in dirs)
            {
                try
                {
                    var path = Path.Combine(dir.Trim('"'), name);
                    if (File.Exists(path)) return path;
                }
                catch (ArgumentException) { }
            }
        return null;
    }

    /// <summary>Run the CLI with the prompt on stdin and no tools at all; its JSON output, or why there is none.</summary>
    private static (string? output, string? error) Invoke(string prompt)
    {
        if (Cli.Value is not { } cli) return (null, "Claude Code's CLI is not on the PATH");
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
            WorkingDirectory = Folder,
        };
        // Plain arguments only (an npm install runs through a .cmd, which cmd.exe parses again).
        var args = new List<string>
        {
            "-p", "--output-format", "json", "--model", Model, "--max-budget-usd", Budget,
            "--system-prompt", "You help a desktop toy decide what to say. Follow the requested output format exactly.",
            // Only this folder's settings (WriteSettings): not the user's, whose hooks would report this call
            // as Claude activity; no MCP servers (slow to connect, never used); nothing in the user's sessions.
            "--setting-sources", "project",
            "--no-session-persistence", "--strict-mcp-config", "--tools", "",
        };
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
            if (root.ValueKind != JsonValueKind.Object) return (null, null, "unexpected output");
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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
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

    private static readonly object LogLock = new();

    /// <summary>
    /// Append to the log: a header line, then the prompt and the outcome when given. Past about 1 MB (a
    /// couple of weeks of rounds) the oldest entries go, down to about half that.
    /// </summary>
    private static void Log(string header, string? prompt, string? outcome)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss}  {header}");
        if (prompt != null) sb.AppendLine(prompt);
        if (outcome != null) sb.AppendLine("-----").AppendLine(outcome);
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(LogPath, sb.ToString());
                if (new FileInfo(LogPath).Length > LogMax)
                {
                    string all = File.ReadAllText(LogPath);
                    int cut = all.IndexOf("\n===== ", Math.Max(0, all.Length - (int)LogKeep), StringComparison.Ordinal);
                    if (cut >= 0) File.WriteAllText(LogPath, all[(cut + 1)..]);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
