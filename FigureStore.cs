using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DeskShardling;

/// <summary>
/// The drawings husks may take. A chosen set comes with the program (assets/figures.txt): what fits the weather, the
/// hour, the season or a festival, left without a word about it. With the web turned on there are also drawings
/// found on Wikimedia Commons by a random everyday word, turned into figures and kept as small files under
/// %LOCALAPPDATA%. Only the word is sent, and it goes online once in a long while, when the stock runs low.
/// </summary>
internal static class FigureStore
{
    private const int Full = 10, Low = 3;
    private const int MaxSearches = 15;                 // for one filling
    private const int PauseMs = 300, SearchPauseMs = 6000;    // between pictures, between searches: asked faster, the server refuses
    private const int PerWord = 4;                      // pictures tried of each word
    private static readonly TimeSpan Every = TimeSpan.FromHours(3);   // from one filling (or a failed one) to the next
    private static readonly HttpClient Http = CreateClient();
    private static DateTime _tried = DateTime.MinValue;
    private static int _busy;
    private static CancellationTokenSource _stop = new();

    private static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShardling", "figures");

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DeskShardling");
        return http;
    }

    private static string[] Files()
    {
        try { return Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.txt") : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// A drawing for the next husk, null for none. With <paramref name="web"/>, half the time one from the stock; else
    /// one of the built-in set that fits now, a festival or the rain before the mere hour or season.
    /// </summary>
    public static Figure? Next(bool web) => web && Random.Shared.Next(2) == 0 && Take() is { } f ? f : Fitting(DateTime.Now);

    /// <summary>Take a drawing out of the stock; null if there is none.</summary>
    internal static Figure? Take()
    {
        var files = Files();
        Random.Shared.Shuffle(files);
        foreach (var file in files)
        {
            try
            {
                string text = File.ReadAllText(file);
                File.Delete(file);
                return Figure.Parse(text);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException) { }
        }
        return null;
    }

    /// <summary>Fill the stock in the background if it runs low, at most every few hours. Cheap to call at any time.</summary>
    public static void Refill()
    {
        if (DateTime.UtcNow - _tried < Every || Interlocked.Exchange(ref _busy, 1) == 1) return;
        _tried = DateTime.UtcNow;
        _stop = new CancellationTokenSource();
        var stop = _stop.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                int have = Files().Length;
                if (have > Low) return;
                Directory.CreateDirectory(Folder);
                int found = 0;
                await foreach (var c in Find(Shuffled().Take(MaxSearches), stop))
                {
                    if (c.Figure == null) continue;
                    File.WriteAllText(Path.Combine(Folder, $"{c.Word}-{Guid.NewGuid():N}.txt"), c.Figure.ToText());
                    if (have + ++found >= Full) break;
                }
                Log.Write($"figures: {found} new drawings");
            }
            catch (Exception e) when (IsOffline(e) || e is IOException or UnauthorizedAccessException) { Log.Write($"figures: {e.Message}"); }
            finally { Volatile.Write(ref _busy, 0); }
        });
    }

    /// <summary>The web was turned off: end a filling under way, and let one start at once when it is turned on again.</summary>
    public static void Stop()
    {
        if (Volatile.Read(ref _busy) == 0) return;
        _stop.Cancel();
        _tried = DateTime.MinValue;
    }

    private static bool IsOffline(Exception e) =>
        e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException;

    /// <summary>A picture that came up, with its figure or why it makes none.</summary>
    internal sealed record Candidate(string Word, string Title, FigureMaker.Picture Picture, Figure? Figure, string Why);

    /// <summary>Everyday words in random order.</summary>
    internal static string[] Shuffled()
    {
        var words = Words.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Random.Shared.Shuffle(words);
        return words;
    }

    /// <summary>Search one word after another and try a few drawings of each.</summary>
    internal static async IAsyncEnumerable<Candidate> Find(IEnumerable<string> words, [EnumeratorCancellation] CancellationToken stop = default)
    {
        foreach (var word in words)
        {
            // By file name only: a search of the whole text is mostly answered "too busy" (seen 2026-12-30).
            string url = "https://commons.wikimedia.org/w/api.php?action=query&format=json&generator=search&gsrnamespace=6&gsrlimit=10&gsrsort=random" +
                         "&prop=imageinfo&iiprop=url&iiurlwidth=500&gsrsearch=" +
                         Uri.EscapeDataString($"intitle:{word} -intitle:map -intitle:flag -intitle:logo -intitle:diagram filetype:drawing");
            var found = new List<(string Title, string Url)>();
            using (var doc = JsonDocument.Parse(await Http.GetStringAsync(url, stop)))
            {
                if (doc.RootElement.TryGetProperty("error", out var err)) throw new HttpRequestException(err.GetProperty("code").GetString());
                if (doc.RootElement.TryGetProperty("query", out var query))
                    foreach (var page in query.GetProperty("pages").EnumerateObject())
                        if (page.Value.TryGetProperty("imageinfo", out var info) && info[0].TryGetProperty("thumburl", out var thumb))
                            found.Add((page.Value.GetProperty("title").GetString()!, thumb.GetString()!));
            }
            await Task.Delay(SearchPauseMs, stop);
            foreach (var (title, thumb) in found.OrderBy(_ => Random.Shared.Next()).Take(PerWord))
            {
                Candidate? c = null;
                try
                {
                    var pic = FigureMaker.Decode(await Http.GetByteArrayAsync(thumb, stop));
                    var figure = FigureMaker.Make(pic, out string why);
                    c = new Candidate(word, title, pic, figure, why);
                }
                catch (Exception e) when (e is HttpRequestException { StatusCode: not null and not System.Net.HttpStatusCode.TooManyRequests } or SharpGen.Runtime.SharpGenException) { }   // this one can't be had
                if (c != null) yield return c;
                await Task.Delay(PauseMs, stop);
            }
        }
    }

    private static readonly (string Tag, bool Occasion, string Words)[] Moments =
    {
        ("rain", true, "umbrella cloud frog duck snail"),
        ("lunarnewyear", true, "firecracker firework"),
        ("xmas", true, "reindeer bell candle gift"),
        ("halloween", true, "pumpkin ghost witch bat"),
        ("newyear", true, "firework champagne clock"),
        ("hot", false, "sun ice-cream cactus"),
        ("cold", false, "snowflake snowman glove"),
        ("late", false, "moon owl star lamp"),
        ("morning", false, "bird cup"),
        ("spring", false, "tulip butterfly cherry"),
        ("autumn", false, "leaf acorn mushroom"),
    };

    /// <summary>The built-in set by word; a word may have several.</summary>
    private static readonly Lazy<ILookup<string, string>> BuiltIn = new(() =>
    {
        using var s = typeof(FigureStore).Assembly.GetManifestResourceStream("figures.txt");
        if (s == null) return Array.Empty<string>().ToLookup(l => l);
        using var r = new StreamReader(s);
        return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l[0] != '#')
                .Select(l => l.TrimEnd('\r').Split('\t', 2)).ToLookup(p => p[0], p => p[1].Replace('\t', '\n'));
    });

    internal static IEnumerable<(string Word, Figure Figure)> AllBuiltIn() =>
        BuiltIn.Value.SelectMany(g => g.Select(t => (g.Key, Figure.Parse(t, ColoursOf(g.Key)))));

    /// <summary>
    /// Shades of the thing's own colour, which makes a plain shape (a pumpkin, a frog) much easier to make out;
    /// null for what comes in any colour (an umbrella, a cup), left to chance as the web's are.
    /// </summary>
    internal static Rgb[]? ColoursOf(string word) => Shades.FirstOrDefault(s => s.Words.Split(' ').Contains(word)).Colours
        ?.Split(' ').Select(c => Settings.ParseHex(c)!.Value).ToArray();

    private static readonly (string Words, string Colours)[] Shades =
    {
        ("frog cactus", "#1FA84F #5CCB3A #0E7F5B #9ADB3C"),
        ("duck star", "#FFC21F #FFA012 #FFDD55 #E8850C"),
        ("sun candle champagne", "#FFC21F #FF8A1C #FFE27A #F2603A"),
        ("snail reindeer acorn owl", "#D9701E #A84A14 #FF9A3C #E8B02A"),
        ("cloud snowflake snowman", "#8FD3FF #5AA9F0 #C9ECFF #3F7FDB"),
        ("ghost", "#9A7CFF #6E5AE8 #C49CFF #4F7BF0"),
        ("moon bell", "#FFC21F #F09A12 #FFD84A #E87A1A"),
        ("firecracker gift glove", "#E8283C #B3162E #FF5A4A #FFC21F"),
        ("pumpkin", "#FF8A1C #E8640C #FFB04A #C74A0A"),
        ("witch bat", "#7A3FC8 #4B2A93 #A56BE8 #2F3E9E"),
        ("tulip cherry mushroom", "#E8283C #FF6A7A #B3162E #FF4A5E"),
        ("leaf", "#E8640C #C7371A #FFB02A #F08A1C"),
        ("ice-cream", "#FF5FA0 #FF8FBF #E8407A #FFB02A"),
        ("butterfly", "#3F6FF0 #7A4FE0 #39B8F0 #5A8CFF"),
    };

    /// <summary>The words that fit a moment; a festival or the rain comes before the rest.</summary>
    internal static string[] WordsAt(DateTime now)
    {
        var holds = Moments.Where(m => m.Tag == "halloween" ? now.Month == 10 && now.Day >= 25 : LinePack.Holds(m.Tag, now)).ToList();
        if (holds.Any(m => m.Occasion)) holds.RemoveAll(m => !m.Occasion);
        return holds.SelectMany(m => m.Words.Split(' ')).ToArray();
    }

    /// <summary>A built-in one for a weather line's tag (rain, hot, cold).</summary>
    internal static Figure? ForWeather(string tag) => OneOf(Moments.First(m => m.Tag == tag).Words.Split(' '));

    /// <summary>Any built-in one, fitting or not.</summary>
    internal static Figure? Any() => OneOf(BuiltIn.Value.Select(g => g.Key).ToArray());

    private static Figure? Fitting(DateTime now) => OneOf(WordsAt(now));

    private static Figure? OneOf(string[] fitting)
    {
        var words = fitting.Where(BuiltIn.Value.Contains).ToArray();
        if (words.Length == 0) return null;
        string word = words[Random.Shared.Next(words.Length)];
        var ways = BuiltIn.Value[word].ToArray();
        return Figure.Parse(ways[Random.Shared.Next(ways.Length)], ColoursOf(word));
    }

    private const string Words =
        "cat dog rabbit horse fish bird owl duck swan goose rooster eagle parrot penguin fox wolf bear deer elephant giraffe lion tiger " +
        "monkey mouse squirrel hedgehog turtle frog snake lizard dinosaur dragon unicorn whale dolphin shark octopus crab snail butterfly " +
        "bee beetle spider bat pig cow sheep goat camel kangaroo koala panda seahorse starfish shell " +
        "tree leaf flower rose tulip sunflower mushroom cactus acorn apple pear banana cherry strawberry lemon pineapple carrot pumpkin corn " +
        "teapot cup mug bottle wineglass jug kettle spoon fork knife pan cake bread cheese egg icecream candle lamp lantern lightbulb " +
        "chair table clock hourglass key lock bell book pencil pen scissors hammer wrench saw axe anvil umbrella hat crown shoe boot glove " +
        "shirt dress glasses ring vase basket bucket broom ladder guitar violin trumpet drum piano harp flute microphone " +
        "car bus truck train tram bicycle motorcycle tractor ship sailboat submarine anchor airplane helicopter rocket balloon parachute " +
        "house castle church lighthouse windmill tower bridge tent igloo barn fountain mountain volcano island cloud moon sun star snowflake " +
        "robot ghost witch wizard knight pirate mermaid angel skull heart hand foot eye mask chess dice kite camera telephone television computer";
}
