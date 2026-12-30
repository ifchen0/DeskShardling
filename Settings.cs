using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskShardling;

public enum QuoteFrequency { Off, Rare, Often }

/// <summary>
/// User settings in %APPDATA%\DeskShardling\settings.json (outside the program folder, which may be read-only).
/// Missing or broken files fall back to defaults; nothing is read from the user's files until they pick a folder.
/// </summary>
public sealed class Settings
{
    /// <summary>Folder of .md notes to quote from; null until the user picks one.</summary>
    public string? NotesFolder { get; set; }

    /// <summary>
    /// Quote the notes folder (Do something, the timed bubbles, Claude's remarks); off, nothing is read
    /// from it. Files from before it existed take it from <see cref="Quotes"/>, which used to mean both.
    /// </summary>
    public bool UseNotes { get; set; } = true;

    /// <summary>How often the toy says something by itself (built-in lines and notes); off for new users.</summary>
    public QuoteFrequency Quotes { get; set; } = QuoteFrequency.Off;

    /// <summary>How often it talked while that was on, to go back to when it is turned on again.</summary>
    public QuoteFrequency QuotesWhenOn { get; set; } = QuoteFrequency.Rare;

    /// <summary>
    /// Let the Claude Code CLI pick a few lines from the notes and from the last few days of the user's Claude
    /// Code transcripts, and say one line of the toy's own about each. Sends a sample of quotes from the notes
    /// (only while the notes are quoted) and of the transcripts; off until turned on. A new key: the old
    /// ClaudePicks covered the notes alone, and its leave doesn't reach the transcripts, so it is dropped.
    /// </summary>
    public bool ClaudeRemarks { get; set; }

    /// <summary>The old chime-only switch, now part of <see cref="Sounds"/>: read once to carry it over, never written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ClaudeChime { get; set; }

    /// <summary>
    /// Double-click opens a chat with Claude Code (through its CLI, with the user's own settings)
    /// instead of shattering the cube. Off until turned on.
    /// </summary>
    public bool ClaudeChat { get; set; }

    /// <summary>The chat's session, continued the next time it opens; null for a new one.</summary>
    public string? ChatSession { get; set; }

    /// <summary>Chats with Remote Control (/rc) on: it is turned on again whenever one is opened, until turned off there.</summary>
    public List<string> ChatRemote { get; set; } = new();

    /// <summary>The day each scheduled prompt (<see cref="ScheduleFile"/>) last ran ("yyyy-MM-dd"), by prompt.</summary>
    public Dictionary<string, string> ScheduleLastRun { get; set; } = new();

    /// <summary>Scheduled runs that ended and wait to be told to the user, oldest first.</summary>
    public List<ScheduledResult> ScheduleWaiting { get; set; } = new();

    /// <summary>Size of the cube, 0.5 to 2 (mouse wheel over it).</summary>
    public double Size { get; set; } = 1;

    /// <summary>Let the cube size itself to the free space where it settles, around <see cref="Size"/>; off until turned on.</summary>
    public bool FitSize { get; set; }

    /// <summary>
    /// Colour of the liquid: "Default" (blue), "Accent" (follows the Windows accent colour),
    /// "Random" (the recolour trick keeps its last colour) or "#RRGGBB".
    /// </summary>
    public string WaterColor { get; set; } = DefaultWater;

    /// <summary>With random water, the colour the recolour trick last left ("#RRGGBB").</summary>
    public string? RandomWaterColor { get; set; }

    public const string DefaultWater = "Default", AccentWater = "Accent", RandomWater = "Random";

    /// <summary>Draw the liquid fully opaque instead of see-through.</summary>
    public bool OpaqueWater { get; set; }

    /// <summary>
    /// Sounds: glass knocks on bounces and cracks on breaks, and (with Claude activity shown) a soft chime
    /// when a session waits on the user out of their sight. On until turned off; a saved choice is kept.
    /// </summary>
    public bool Sounds { get; set; } = true;

    /// <summary>Keep to the monitor it is on; only dragging or summoning it moves it to another (a throw stays on the monitor it was let go on).</summary>
    public bool StayOnScreen { get; set; }

    /// <summary>The colour in <paramref name="s"/> if it is "#RRGGBB", else null.</summary>
    public static Rgb? ParseHex(string? s) =>
        s is { Length: 7 } && s[0] == '#' && int.TryParse(s.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out int v)
            ? new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v)
            : null;

    public static string ToHex(Rgb c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>Look for a newer release on GitHub now and then (only reads the release list).</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>
    /// Look up the weather outside (place from the IP address, then the current weather there) for the
    /// built-in lines about rain, heat and cold and the drawings husks take; off, those go by the season and rain never comes up.
    /// </summary>
    public bool CheckWeather { get; set; } = true;

    /// <summary>
    /// Now and then leave a husk shaped like a drawing. The drawings are looked up on Wikimedia Commons by a random
    /// word, a few at a time and seldom; nothing else is sent. Off until turned on.
    /// </summary>
    public bool FigureHusks { get; set; }

    /// <summary>
    /// Read a few serious events from the Windows event logs (unexpected power loss, hardware and disk errors)
    /// for the built-in lines about them; read on the PC only, nothing is sent.
    /// </summary>
    public bool CheckHealth { get; set; } = true;

    /// <summary>The newest version already announced, so each is mentioned only once.</summary>
    public string? NotifiedVersion { get; set; }

    /// <summary>
    /// Files to leave out, as wildcard patterns matched against the path relative to the notes folder
    /// and against the file name, e.g. "*private*", "Work\*", "todo.md".
    /// </summary>
    public List<string> Exclude { get; set; } = new();

    public static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskShardling", "settings.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep non-ASCII folder names readable
        Converters = { new JsonStringEnumConverter() },
    };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                string text = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<Settings>(text, Json) ?? new Settings();
                // Before UseNotes, turning quotes off was also the way to stop quoting the notes.
                if (!HasProperty(text, nameof(UseNotes))) s.UseNotes = s.Quotes != QuoteFrequency.Off;
                bool oldChime = s.ClaudeChime != null;
                s.Normalized();
                if (oldChime) s.Save();                 // carried over to Sounds: drop the old key for good
                return s;
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"settings: {e.Message}; using defaults");
        }
        return new Settings();
    }

    private static bool HasProperty(string json, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.EnumerateObject().Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Hand-edited values made safe: nulls become defaults, numbers come back into range.</summary>
    private Settings Normalized()
    {
        Exclude ??= new();
        Exclude.RemoveAll(string.IsNullOrWhiteSpace);
        if (ClaudeChime == true) Sounds = true;         // whoever wanted the chime wanted sound
        ClaudeChime = null;
        ChatRemote ??= new();
        ChatRemote.RemoveAll(string.IsNullOrWhiteSpace);
        ScheduleLastRun ??= new();
        ScheduleWaiting ??= new();
        ScheduleWaiting.RemoveAll(w => w == null || string.IsNullOrEmpty(w.Session));
        if (!double.IsFinite(Size)) Size = 1;
        Size = Math.Clamp(Size, 0.5, 2);
        if (!Enum.IsDefined(Quotes)) Quotes = QuoteFrequency.Off;
        if (!Enum.IsDefined(QuotesWhenOn) || QuotesWhenOn == QuoteFrequency.Off) QuotesWhenOn = QuoteFrequency.Rare;
        if (string.IsNullOrWhiteSpace(NotesFolder)) NotesFolder = null;
        WaterColor = WaterColor?.Trim() ?? DefaultWater;
        if (WaterColor.Equals(AccentWater, StringComparison.OrdinalIgnoreCase)) WaterColor = AccentWater;
        else if (WaterColor.Equals(RandomWater, StringComparison.OrdinalIgnoreCase)) WaterColor = RandomWater;
        else if (ParseHex(WaterColor) is { } c) WaterColor = ToHex(c);
        else WaterColor = DefaultWater;
        return this;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"settings: save failed: {e.Message}");
        }
    }
}
