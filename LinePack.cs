using System.Globalization;
using System.Text.Json;

namespace DeskShardling;

/// <summary>
/// The toy's own built-in lines (assets\lines_*.txt, made by tools\linepack): something to say with no notes
/// folder and no Claude. One pack per language, chosen by Windows' display language, loaded on first use.
/// Some lines are tagged with when they fit (Monday, lunch, winter, Lunar New Year, rain...): those come up
/// half the time while their moment lasts; the weather ones go by <see cref="Weather"/>, the power-loss,
/// hardware and disk ones by <see cref="SystemHealth"/> (once per event). Lines are dealt like a shuffled deck: none comes again until the
/// whole pack has been said, and what was said is kept between runs. The few weather lines are the exception: at
/// most one every few hours, and over again once those that fit have all been said.
/// </summary>
internal sealed class LinePack
{
    private sealed record Line(string Text, string[] Tags);

    private List<Line>? _lines;
    private HashSet<uint>? _said;
    private readonly bool _keep = true;                 // write down what was said
    private static readonly TimeSpan WeatherGap = TimeSpan.FromHours(4);
    private DateTime _weatherAt = DateTime.MinValue;

    public LinePack() { }

    /// <summary>For tests: starts from <paramref name="said"/> and leaves the record on disk alone.</summary>
    internal LinePack(IEnumerable<uint> said) { _said = new(said); _keep = false; }

    private static string? WeatherTag(Line line) => line.Tags.FirstOrDefault(t => t is "rain" or "hot" or "cold");
    private static string StatePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShardling", "lines.json");

    /// <summary>The next line for <paramref name="now"/>; null only if the pack couldn't be read.</summary>
    public Quote? Next(DateTime now)
    {
        _lines ??= Load();
        _said ??= LoadSaid();
        if (_lines.Count == 0) return null;
        var weather = now - _weatherAt < WeatherGap ? [] : _lines.Where(l => WeatherTag(l) != null && l.Tags.All(tag => Holds(tag, now))).ToList();
        if (weather.All(l => _said.Contains(Hash(l.Text)))) foreach (var l in weather) _said.Remove(Hash(l.Text));
        var timely = _lines.Where(l => l.Tags.Length > 0 && (WeatherTag(l) == null || weather.Contains(l)) && !_said.Contains(Hash(l.Text)) && l.Tags.All(tag => Holds(tag, now))).ToList();
        var plain = _lines.Where(l => l.Tags.Length == 0 && !_said.Contains(Hash(l.Text))).ToList();
        if (plain.Count == 0)
        {
            // The whole pack has been said: shuffle it again.
            _said.Clear();
            plain = _lines.Where(l => l.Tags.Length == 0).ToList();
            if (plain.Count == 0) plain = _lines;
        }
        var pool = timely.Count > 0 && Random.Shared.Next(2) == 0 ? timely : plain;
#if DEBUG
        // Debug aid: DS_LINE=<tag> makes every line one with that tag, whether it holds or not.
        if (Environment.GetEnvironmentVariable("DS_LINE") is { Length: > 0 } force &&
            _lines.Where(l => l.Tags.Contains(force)).ToList() is { Count: > 0 } forced) pool = forced;
#endif
        var line = pool[Random.Shared.Next(pool.Count)];
        _said.Add(Hash(line.Text));
        if (_keep) SaveSaid(_said);
        string? about = WeatherTag(line);
        if (about != null) _weatherAt = now;
        if (line.Tags.Length > 0) SystemHealth.Said(line.Tags);
        var (caption, cited) = Caption(line);
        return new Quote(line.Text, caption, Cited: cited, Weather: about);
    }

    /// <summary>
    /// Where a line comes from, by feature: a weather line with a reading names Open-Meteo and that reading,
    /// an event-log line the event; any other line is small talk. Cited when a real source is named: such a
    /// bubble can be carried on in the chat.
    /// </summary>
    private (string Caption, bool Cited) Caption(Line line)
    {
        if (WeatherTag(line) != null && Weather.Reading is { } w)
            return ($"Open-Meteo · {(w.Rain ? _words.Rain + " " : "")}{w.Temp.ToString("0", CultureInfo.InvariantCulture)}°C", true);
        if (line.Tags.Any(t => t is "powerloss" or "whea" or "disk") && SystemHealth.Cite(line.Tags) is { } ev)
            return ($"{_words.EventLog} · {ev}", true);
        return (_words.Chatter, false);
    }

    private List<string>? _nods;
    private readonly Queue<string> _nodded = new();

    /// <summary>
    /// A half-hearted word on a quote from the notes ("Mm-hm."): it has nothing to say about it, but answers.
    /// None of the last half of them again; null only if they couldn't be read.
    /// </summary>
    public string? Nod()
    {
        _nods ??= Parse(Read(PackName(CultureInfo.CurrentUICulture), "nods") ?? "").Select(l => l.Text).ToList();
        var left = _nods.Where(n => !_nodded.Contains(n)).ToList();
        if (left.Count == 0) return null;
        string nod = left[Random.Shared.Next(left.Count)];
        _nodded.Enqueue(nod);
        if (_nodded.Count > _nods.Count / 2) _nodded.Dequeue();
        return nod;
    }

    private List<string>? _cutoffs, _refusals;

    /// <summary>
    /// What it says when its panel is broken before it had its say ("I wasn't done."); null if they couldn't
    /// be read.
    /// </summary>
    public string? Cutoff() => AnyOf(ref _cutoffs, "cutoffs");

    /// <summary>What it says when asked to do something once too often ("Enough."); null if they couldn't be read.</summary>
    public string? Refusal() => AnyOf(ref _refusals, "refusals");

    private static string? AnyOf(ref List<string>? lines, string kind)
    {
        lines ??= Parse(Read(PackName(CultureInfo.CurrentUICulture), kind) ?? "").Select(l => l.Text).ToList();
        return lines.Count == 0 ? null : lines[Random.Shared.Next(lines.Count)];
    }

    /// <summary>Whether a line's tag holds at <paramref name="now"/> (seasons as north of the equator).</summary>
    internal static bool Holds(string tag, DateTime now) => tag switch
    {
        "mon" => now.DayOfWeek == DayOfWeek.Monday,
        "fri" => now.DayOfWeek == DayOfWeek.Friday,
        "weekend" => now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday,
        "morning" => now.Hour is >= 6 and < 11,
        "lunch" => now.Hour is >= 11 and < 14,
        "afternoon" => now.Hour is >= 13 and < 18,
        "evening" => now.Hour is >= 18 and < 22,
        "late" => now.Hour >= 22 || now.Hour < 4,
        "spring" => now.Month is >= 3 and <= 5,
        "summer" => now.Month is >= 6 and <= 8,
        "autumn" => now.Month is >= 9 and <= 11,
        "winter" => now.Month is 12 or <= 2,
        "newyear" => now.Month == 1 && now.Day <= 2 || now.Month == 12 && now.Day == 31,
        "lunarnewyear" => LunarNewYear(now),
        "xmas" => now.Month == 12 && now.Day is 24 or 25,
        "rain" => Weather.Rain,
        "hot" => Weather.IsHot(now),
        "cold" => Weather.IsCold(now),
        "powerloss" or "whea" or "disk" => SystemHealth.Fresh(tag),
        _ => false,
    };

    /// <summary>The eve and the first five days of the first lunar month.</summary>
    private static bool LunarNewYear(DateTime now)
    {
        var cal = new ChineseLunisolarCalendar();
        try
        {
            if (cal.GetMonth(now) == 1 && cal.GetDayOfMonth(now) <= 5) return true;
            var tomorrow = now.AddDays(1);
            return cal.GetMonth(tomorrow) == 1 && cal.GetDayOfMonth(tomorrow) == 1;
        }
        catch (ArgumentOutOfRangeException) { return false; }  // outside the calendar's years
    }

    /// <summary>zh-Hant for Taiwan, Hong Kong and Macau, zh-Hans for other Chinese, en for everything else.</summary>
    private static string PackName(CultureInfo ui)
    {
        if (ui.TwoLetterISOLanguageName != "zh") return "en";
        string n = ui.Name;
        return n.Contains("Hant") || n.EndsWith("-TW") || n.EndsWith("-HK") || n.EndsWith("-MO") ? "zh-Hant" : "zh-Hans";
    }

    /// <summary>Caption words in the loaded pack's language.</summary>
    private sealed record Words(string Rain, string EventLog, string Chatter);

    private Words _words = English;
    private static readonly Words English = new("rain", "Event Viewer", "Small talk");

    private List<Line> Load()
    {
        string pack = PackName(CultureInfo.CurrentUICulture);
        string? text = Read(pack);
        if (text == null) { pack = "en"; text = Read(pack); }
        _words = pack switch
        {
            "zh-Hant" => new("下雨", "事件檢視器", "閒聊"),
            "zh-Hans" => new("下雨", "事件查看器", "闲聊"),
            _ => English,
        };
        return Parse(text ?? "");
    }

    private static string? Read(string pack, string kind = "lines")
    {
        using var s = typeof(LinePack).Assembly.GetManifestResourceStream($"{kind}_{pack}.txt");
        if (s == null) return null;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>One line each: comma-separated tags, a tab, the text; lines starting with # are comments.</summary>
    private static List<Line> Parse(string text)
    {
        var list = new List<Line>();
        foreach (var raw in text.Split('\n'))
        {
            string l = raw.TrimEnd('\r');
            if (l.Length == 0 || l[0] == '#') continue;
            int tab = l.IndexOf('\t');
            string say = (tab >= 0 ? l[(tab + 1)..] : l).Trim();
            if (say.Length == 0) continue;
            var tags = tab > 0 ? l[..tab].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : Array.Empty<string>();
            list.Add(new Line(say, tags));
        }
        return list;
    }

    /// <summary>FNV-1a of the text: stable between runs, unlike string.GetHashCode.</summary>
    private static uint Hash(string s)
    {
        uint h = 2166136261;
        foreach (char c in s) { h ^= c; h *= 16777619; }
        return h;
    }

    private static HashSet<uint> LoadSaid()
    {
        try
        {
            if (File.Exists(StatePath)) return JsonSerializer.Deserialize<HashSet<uint>>(File.ReadAllText(StatePath)) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    private static void SaveSaid(HashSet<uint> said)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(said));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
