using System.Globalization;
using System.IO;
using System.Text.Json;

namespace DeskShardling;

/// <summary>
/// The toy's own built-in lines (assets\lines_*.txt, made by tools\linepack): something to say with no notes
/// folder and no Claude. One pack per language, chosen by Windows' display language, loaded on first use.
/// Some lines are tagged with when they fit (Monday, lunch, winter, Lunar New Year, rain...): those come up
/// half the time while their moment lasts; the weather ones go by <see cref="Weather"/>, the power-loss,
/// hardware and disk ones by <see cref="SystemHealth"/> (once per event). Lines are dealt like a shuffled deck: none comes again until the
/// whole pack has been said, and what was said is kept between runs.
/// </summary>
internal sealed class LinePack
{
    private const string Source = "DeskShardling";

    private sealed record Line(string Text, string[] Tags);

    private List<Line>? _lines;
    private HashSet<uint>? _said;
    private static string StatePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShardling", "lines.json");

    /// <summary>The next line for <paramref name="now"/>; null only if the pack couldn't be read.</summary>
    public Quote? Next(DateTime now)
    {
        _lines ??= Load();
        _said ??= LoadSaid();
        if (_lines.Count == 0) return null;
        var timely = _lines.Where(l => l.Tags.Length > 0 && !_said.Contains(Hash(l.Text)) && l.Tags.All(tag => Holds(tag, now))).ToList();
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
        SaveSaid(_said);
        if (line.Tags.Length > 0) SystemHealth.Said(line.Tags);
        var (caption, cited) = Caption(line);
        return new Quote(line.Text, caption, Cited: cited);
    }

    /// <summary>
    /// Where a line comes from: a weather line names Open-Meteo and the reading it went by (or says it went
    /// by the month while the weather is unknown, as a "probably"), an event-log line the event; a made-up forecast says it
    /// isn't the real weather. Cited when a real source is named: such a bubble can be carried on in the chat.
    /// </summary>
    private (string Caption, bool Cited) Caption(Line line)
    {
        if (line.Tags.Any(t => t is "rain" or "hot" or "cold"))
            return Weather.Reading is { } w
                ? ($"Open-Meteo · {(w.Rain ? _words.Rain + " " : "")}{w.Temp.ToString("0", CultureInfo.InvariantCulture)}°C", true)
                : ($"{Source} · {(line.Tags.Contains("hot") ? _words.ProbablyHot : _words.ProbablyCold)}", false);
        if (line.Tags.Any(t => t is "powerloss" or "whea" or "disk") && SystemHealth.Cite(line.Tags) is { } ev)
            return ($"{_words.EventLog} · {ev}", true);
        return (MadeUpForecast(line) ? $"{Source} · {_words.Joke}" : Source, false);
    }

    /// <summary>
    /// An untagged line posing as a weather report: its caption says it isn't the real weather, as
    /// "Today's forecast: sunny..." could be taken for the real sky.
    /// </summary>
    private static bool MadeUpForecast(Line line) =>
        (line.Text.Contains("天氣") || line.Text.Contains("預報") || line.Text.Contains("天气") || line.Text.Contains("预报") ||
         line.Text.Contains("forecast", StringComparison.OrdinalIgnoreCase) || line.Text.Contains("weather", StringComparison.OrdinalIgnoreCase));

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
    private sealed record Words(string Rain, string ProbablyHot, string ProbablyCold, string Joke, string EventLog);

    private Words _words = English;
    private static readonly Words English = new("rain", "probably hot", "probably cold", "made up", "Event Viewer");

    private List<Line> Load()
    {
        string pack = PackName(CultureInfo.CurrentUICulture);
        string? text = Read(pack);
        if (text == null) { pack = "en"; text = Read(pack); }
        _words = pack switch
        {
            "zh-Hant" => new("下雨", "大概很熱", "大概很冷", "亂報的", "事件檢視器"),
            "zh-Hans" => new("下雨", "大概很热", "大概很冷", "乱报的", "事件查看器"),
            _ => English,
        };
        return Parse(text ?? "");
    }

    private static string? Read(string pack)
    {
        using var s = typeof(LinePack).Assembly.GetManifestResourceStream($"lines_{pack}.txt");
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
