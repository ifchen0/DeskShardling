using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeskShardling;

/// <summary>
/// Remarks by Claude, each on another matter: a few notes and Claude Code conversations (<see cref="RemarkSource"/>)
/// go to the Claude Code CLI, which chooses among them, and back come a title (what the matter is, shown
/// beside the remark) and one remark for each. One matter gets one remark and then sits out: it is the same
/// thing over and over that wears out, not a weak line. They stay at the level of the story: the owner
/// remembers roughly what it was about and none of the details.
/// Runs rarely (when the user comes back to the computer, when the stock runs out), in the background,
/// isolated from the user's own Claude Code setup: its own working folder whose settings are the only ones
/// loaded (so none of the user's hooks, and no CLAUDE.md), no tools, no MCP servers, no saved session.
/// Nothing but those texts and what it said lately goes out, and nothing comes back but the remarks.
/// </summary>
internal sealed partial class ClaudePicks
{
    private const string Model = "sonnet";
    private const int Most = 5;                                           // remarks in one request, of the sources offered
    private const int LatestShown = 12;                                   // latest remarks it is shown, against catchphrases
    private static readonly TimeSpan Rest = TimeSpan.FromDays(3);         // a source remarked on, or on the same matter, sits out this long
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(12);    // a stock this old is dropped
    private const string Budget = "0.2";                                   // USD cap per call (one costs about 0.1)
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
        _state.Picks.RemoveAll(q => q.Title == null);   // from before remarks said what they are about
        _state = _state with { Picks = _state.Picks.DistinctBy(q => q.Key).ToList() };  // from when several were on one source
    }

    /// <summary>When a request was last started, whether or not it brought anything.</summary>
    public DateTime LastTried { get { lock (_lock) return _state.Tried; } }

    /// <summary>The last request failed (a usage limit, say): worth trying again sooner.</summary>
    public bool LastFailed { get { lock (_lock) return _state.Failed; } }

    public bool Asking => _task is { IsCompleted: false };

    /// <summary>Ask in the background. Ignored while a request is already running.</summary>
    public void Ask(string? notesFolder, IReadOnlyCollection<string> exclude)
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
            try { (picks, error) = Run(notesFolder, exclude, now); }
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

    /// <summary>
    /// Drop the picks already said: another copy of the toy (a test build) may have started with the same
    /// stock. Reads the history file, so only when about to say one.
    /// </summary>
    public void DropSaid()
    {
        lock (_lock)
        {
            if (_state.Picks.Count == 0) return;
            var said = LoadHistory().Said.Select(s => (s.Key, s.Text)).ToHashSet();
            if (_state.Picks.RemoveAll(q => q.Key != null && said.Contains((q.Key, q.Text))) > 0) Save(StatePath, _state);
        }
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

    /// <summary>
    /// One synchronous round: the picks, or null and why not. The notes Claude finds unfit (several unrelated
    /// matters, so no one title covers them) and the sources on a matter lately remarked on from another (a note and the
    /// conversation it came from) are remembered, so they don't take up a place again; the latter only for a while.
    /// </summary>
    public static (List<Quote>? picks, string? error) Run(string? notesFolder, IReadOnlyCollection<string> exclude, DateTime now)
    {
        try
        {
            // The folder's settings keep the user's CLAUDE.md and hooks out of every call: no call without them.
            if (!WriteSettings()) return Fail("couldn't write the settings for the Claude call");

            var history = LoadHistory();
            var resting = history.Said.Where(s => now - s.At < Rest).Select(s => s.Key)
                                 .Concat(history.Unfit.Where(u => !u.Same || now - u.At < Rest).Select(u => u.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var offer = RemarkSource.Offer(notesFolder, exclude, now, resting.Contains);
            if (offer.Count == 0) return Fail("nothing to remark on");

            // Only what came from places that may still go to Claude: no notes while they are not quoted.
            var said = history.Said.Where(s => s.Key.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || InFolder(s.Key, notesFolder)).ToList();
            var (output, error) = Invoke(Prompt(offer, said, now));
            string? cost = null;
            Reply? reply = null;
            if (output != null) (reply, cost, error) = ParseReply(output, offer.Count);
            // Which texts went is logged, not the texts.
            Log($"remarks  cost {cost ?? "?"} USD  {error ?? (reply!.Says.Count > 0 ? "ok" : "nothing chosen")}",
                string.Join("\n", offer.Select((o, i) => $"{i + 1}. {o.source.Path}" +
                    (reply == null ? "" : reply.Unfit.Contains(i) ? "  (unfit)" : reply.Same.Contains(i) ? "  (same matter)" : ""))),
                reply == null ? output : string.Join("\n", reply.Says.Select(s => $"{s.Text + 1}. [{s.Title}]\n    → ({s.Tone}, {s.Face ?? "plain"}) {s.Remark}")));
            if (reply == null) return (null, error);

            // A conversation always has a main matter: at times it is called unfit all the same, and isn't kept out for that.
            RecordUnfit(reply.Unfit.Where(i => !offer[i].source.Chat).Select(i => new Skipped(now, offer[i].source.Path))
                             .Concat(reply.Same.Select(i => new Skipped(now, offer[i].source.Path, Same: true))).ToList());
            if (reply.Says.Count == 0) return (null, "nothing to remark on");

            // One from each project in turn, so two in a row are seldom from the same one.
            return (reply.Says.GroupBy(s => offer[s.Text].source.Group).SelectMany(g => g.Select((s, turn) => (s, turn)))
                         .OrderBy(x => x.turn).Select(x => ToQuote(x.s)).ToList(), null);

            Quote ToQuote(Say s)
            {
                var (source, text) = offer[s.Text];
                string kind = Language.Traditional ? (source.Chat ? "對話" : "筆記") : source.Chat ? "Chat" : "Note";
                return new Quote(s.Remark, kind, source.Edited, source.Path, source.Chat ? null : source.Path,
                                 Transcript: source.Chat ? source.Path : null, Title: s.Title,
                                 Excerpt: RemarkSource.Excerpt(text, Random.Shared.NextDouble()), Tone: s.Tone, Face: s.Face);
            }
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
    /// The request: of the texts offered, the best few, with a title and one remark on each. More are offered
    /// than asked for, since the model writes close to the most it is allowed whatever it is given. Asked only
    /// for remarks, it summed the text up; asked for reactions but with the details left in, they made no sense
    /// to someone who had forgotten the text. It sees nothing else about the owner.
    /// </summary>
    private static string Prompt(List<(RemarkSource source, string text)> offer, List<Said> said, DateTime now)
    {
        var (unit, titleLo, titleHi, sayLo, sayHi) = Language.Lengths;
        var matters = said.Where(s => now - s.At < Rest).Select(s => s.Title).OfType<string>().Distinct().ToList();
        var latest = said.TakeLast(LatestShown).ToList();
        var tones = latest.Select(s => s.Tone).OfType<string>().Distinct().ToList();
        var sb = new StringBuilder();
        sb.AppendLine($"Below are {offer.Count} texts: the start of notes of the owner's, and the start and end of conversations the owner " +
                      "had with Claude Code. A tiny glass-cube desktop toy says things of its own about them in a speech bubble, one " +
                      "remark at a time, minutes to an hour apart, glanced at in passing. The texts are not shown. The owner has been " +
                      "through them, but remembers only roughly what each was about, none of the details.");
        sb.AppendLine();
        sb.AppendLine($"Choose up to {Most} texts that give the best remark, each on a different matter, and write one remark on each. " +
                      "Fewer is fine. Of a conversation that goes through several matters, take the one it spends most on and " +
                      "leave the others out. Never choose, but list by number:");
        sb.AppendLine("- under \"unfit\": a note that is a collection of unrelated matters (a glossary, a running log, a set of cases or " +
                      "tips), so that no single plain sentence could say what it is about;");
        sb.AppendLine("- under \"same\": a text on the same matter as one you chose" + (matters.Count > 0 ? ", or as one the toy lately remarked on (below)" : "") +
                      ": the same fault, task or change, even if told differently or taken further; not merely the same machine, " +
                      "project or kind of problem.");
        sb.AppendLine();
        if (matters.Count > 0)
        {
            sb.AppendLine("Matters lately remarked on:");
            foreach (var m in matters) sb.AppendLine("- " + m);
            sb.AppendLine();
        }
        sb.AppendLine("For each text chosen, first a title, shown beside the remark: the background someone needs to follow it. One plain " +
                      "sentence saying what the matter is (which thing, what goes wrong or was being done), in everyday " +
                      "words, as you would remind a colleague who asks \"which one was that?\". It has its own room, " +
                      $"{titleLo} to {titleHi} {unit}, and doesn't count towards the remark's length. No file names, no verdict, no joke.");
        sb.AppendLine();
        sb.AppendLine($"Then the remark, {sayLo} to {sayHi} {unit}:");
        sb.AppendLine("- With only the title read, it must be understood at once. Don't repeat the title's background in it.");
        sb.AppendLine("- Stay at the level of the story: what happened, where it is stuck, what turned out to be a false trail, whose " +
                      "job the fix is, how it will end. Leave out signal names, register names, measured values, version numbers, " +
                      "code symbols and dates, unless the title already names them.");
        sb.AppendLine("- React, don't report. If it could stand as a line in a summary, rewrite it. Facts (how long and how often too) must be true to the text, " +
                      "and no firmer than it puts them; a guess must sound like a guess.");
        sb.AppendLine("- Each takes a different tone (a dry jab, a doubt, sympathy, a bet on how it ends, a question, relief, an irony, " +
                      "...), named in a word or two, and no two are built alike." +
                      (tones.Count > 0 ? $" Lately used, so rather others: {string.Join(", ", tones)}." : ""));
        sb.AppendLine("- The toy's face as it says it: \"plain\" is the usual one, for about half of them or more. Only when the remark clearly calls for it: " +
                      "\"flat\" (a dry jab, resigned, ironic), \"doubt\" (doesn't quite believe it, suspects), \"wink\" (a bet, teasing), " +
                      "\"pleased\" (relief, admiration), \"sorry\" (sympathy, worry). If in doubt, plain.");
        sb.AppendLine("- Mostly plain talk; at most one in a frame known at a glance (a news flash, a star rating, a bet).");
        sb.AppendLine($"- Title and remark in {Language.Name}, whatever the language of the text, as a native speaker would say it. " +
                      "No puns on technical terms, no emoji, no greetings; never mention being an AI. Others may see the screen: " +
                      "name no person, company or customer.");
        if (latest.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("The toy's latest remarks. They are here only so that it doesn't get a catchphrase: " +
                          "don't reuse their set phrases, their endings or the way they are built.");
            foreach (var s in latest) sb.AppendLine("- " + s.Text.Replace('\n', ' '));
        }
        sb.AppendLine();
        sb.AppendLine("Reply with JSON only: {\"say\": [{\"text\": <number>, \"title\": \"<title>\", \"tone\": \"<tone>\", \"face\": \"<face>\", \"remark\": \"<remark>\"}, ...], " +
                      "\"unfit\": [<number>, ...], \"same\": [<number>, ...]}");
        for (int i = 0; i < offer.Count; i++)
        {
            var (source, text) = offer[i];
            sb.AppendLine();
            sb.AppendLine($"=== Text {i + 1} ({(source.Chat ? "conversation" : "note")})");
            foreach (var s in said.Where(s => s.Key.Equals(source.Path, StringComparison.OrdinalIgnoreCase)))
                sb.AppendLine("(The toy already said about it, so make another point: " + s.Text.Replace('\n', ' ') + ")");
            sb.AppendLine(text);
        }
        return sb.ToString();
    }

    // The looks a remark may be said with (ToyScene's names); any other answer is the plain one.
    private static readonly string[] Faces = { "Flat", "Doubt", "Wink", "Pleased", "Sorry" };

    /// <summary>One remark in a reply; <paramref name="Text"/> is the index of the text it is on, <paramref name="Face"/> null when plain.</summary>
    private sealed record Say(int Text, string Title, string? Tone, string? Face, string Remark);

    /// <summary>A reply: the remarks, and the indexes of the texts passed over for good or for a while.</summary>
    private sealed record Reply(List<Say> Says, List<int> Unfit, List<int> Same);

    /// <summary>
    /// The CLI's JSON envelope, then the JSON object in its result text, about <paramref name="offered"/> texts.
    /// A remark without a title, on no such text or on one that has its remark already is left out. No
    /// remarks at all is an answer too.
    /// </summary>
    private static (Reply? reply, string? cost, string? error) ParseReply(string output, int offered)
    {
        var (text, cost, error) = Result(output);
        if (text == null) return (null, cost, error);
        int a = text.IndexOf('{'), b = text.LastIndexOf('}');   // a code fence around it is ignored
        if (a < 0 || b < a) return (null, cost, "no JSON object in the reply");
        try
        {
            using var doc = JsonDocument.Parse(text[a..(b + 1)], new JsonDocumentOptions { AllowTrailingCommas = true });
            if (!doc.RootElement.TryGetProperty("say", out var list) || list.ValueKind != JsonValueKind.Array)
                return (null, cost, "no remarks in the reply");
            var says = list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object)
                           .Select(e => new Say(e.TryGetProperty("text", out var n) ? Index(n) : -1, Line(e, "title", 150), Line(e, "tone", 30), Faces.FirstOrDefault(f => f.Equals(Line(e, "face", 20), StringComparison.OrdinalIgnoreCase)), Line(e, "remark", 200)))
                           .Where(s => s.Text >= 0 && s.Title.Length > 0 && s.Remark.Length > 0)
                           .DistinctBy(s => s.Text).Take(Most).ToList();
            if (says.Count == 0 && list.GetArrayLength() > 0) return (null, cost, "no usable remark in the reply");
            var chosen = says.Select(s => s.Text).ToHashSet();
            var unfit = Indexes("unfit").Where(i => !chosen.Contains(i)).ToList();
            return (new Reply(says, unfit, Indexes("same").Where(i => !chosen.Contains(i) && !unfit.Contains(i)).ToList()), cost, null);

            IEnumerable<int> Indexes(string name) =>
                doc.RootElement.TryGetProperty(name, out var l) && l.ValueKind == JsonValueKind.Array
                    ? l.EnumerateArray().Select(Index).Where(i => i >= 0).Distinct() : Array.Empty<int>();
        }
        catch (JsonException e)
        {
            return (null, cost, "unreadable reply: " + e.Message);
        }

        int Index(JsonElement e) => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out int n) && n >= 1 && n <= offered ? n - 1 : -1;

        static string Line(JsonElement o, string name, int max)
        {
            string s = o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? (e.GetString() ?? "").Replace('\n', ' ').Trim() : "";
            if (Language.Traditional) s = Traditional(s);
            return s.Length > max ? s[..(max - 1)] + "…" : s;
        }
    }

    /// <summary>
    /// The language the remarks are written in: Windows' display language, not the notes', which are often
    /// mixed (an English term explained in Chinese) and would mix the remarks too. Traditional for
    /// Taiwan, Hong Kong and Macau. Lengths are the title's and a remark's, from and to; other scripts get
    /// about 2.5 times the count.
    /// </summary>
    private static readonly (string Name, (string Unit, int TitleLo, int TitleHi, int SayLo, int SayHi) Lengths, bool Traditional) Language =
        PickLanguage(CultureInfo.CurrentUICulture);

    private static (string, (string, int, int, int, int), bool) PickLanguage(CultureInfo ui)
    {
        var cjkLength = ("characters (full-width punctuation counts)", 15, 40, 8, 28);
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
                return (name, ("characters", 40, 100, 20, 70), false);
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

    // ------------------------------------------------------------ what was said

    /// <summary>Something the toy said: its source's path as the key, the remark, what the matter was and the remark's tone.</summary>
    private sealed record Said(DateTime At, string Key, string Text, string? Title = null, string? Tone = null);

    /// <summary>A source Claude found unfit to remark on, or (<paramref name="Same"/>) on a matter lately remarked on.</summary>
    private sealed record Skipped(DateTime At, string Path, bool Same = false);

    /// <summary>What it said lately, and the sources it passed over.</summary>
    private sealed record History(List<Said> Said, List<Skipped> Unfit);

    private static readonly TimeSpan SaidKeep = TimeSpan.FromDays(30);     // said things and unfit sources are remembered this long
    private static readonly object HistoryLock = new();
    private static string HistoryPath => Path.Combine(Folder, "history.json");

    private static History LoadHistory()
    {
        lock (HistoryLock)
        {
            var h = Load<History>(HistoryPath);
            var cutoff = DateTime.Now - SaidKeep;
            return new History(h?.Said?.Where(s => s.At > cutoff && s.Key != null).ToList() ?? new(),
                               h?.Unfit?.Where(u => u.At > cutoff && u.Path != null).ToList() ?? new());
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
            h.Said.Add(new Said(DateTime.Now, q.Key, q.Text, q.Title, q.Tone));
            SaveHistory(h);
        }
    }

    private static void RecordUnfit(List<Skipped> passed)
    {
        if (passed.Count == 0) return;
        lock (HistoryLock)
        {
            var h = LoadHistory();
            h.Unfit.AddRange(passed);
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
