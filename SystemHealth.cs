using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace DeskShardling;

/// <summary>
/// Serious trouble in the Windows event logs, for built-in lines tagged powerloss, whea or disk: an unexpected
/// power loss, a hardware (WHEA) error or a disk error in the last week. Program crashes are left out on
/// purpose: most are background processes the user never notices. Only these few events are read, not the
/// whole log, and nothing leaves the PC. Read in the background while the toy is about to say a built-in line,
/// at most every half hour. A tag holds until a line about it has been said; the next newer event brings it back.
/// </summary>
internal static class SystemHealth
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);
    private const string Serious = "(Level=1 or Level=2)";  // critical or error

    private sealed record Kind(string Tag, string Channel, string Filter, TimeSpan Within);

    private static readonly Kind[] Kinds =
    {
        new("powerloss", "System", "Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41", Week),
        new("whea", "System", $"Provider[@Name='Microsoft-Windows-WHEA-Logger'] and {Serious}", Week),
        new("disk", "System", $"(Provider[@Name='disk'] or Provider[@Name='Ntfs'] or Provider[@Name='Microsoft-Windows-Ntfs']) and {Serious}", Week),
    };

    /// <summary>The newest matching event: when, its first data field, and its provider and ID (for the caption).</summary>
    internal sealed record Event(DateTime Utc, string? Data, string? Provider = null, string? Id = null);

    /// <summary>The event behind a line tagged <paramref name="tags"/>, as "Kernel-Power 41 · 12-13 08:10"; null if none.</summary>
    public static string? Cite(IEnumerable<string> tags)
    {
        var found = Volatile.Read(ref _found);
        foreach (var tag in tags)
            if (found.TryGetValue(tag, out var e))
            {
                string who = (e.Provider ?? tag).Replace("Microsoft-Windows-", "");
                return $"{who}{(e.Id != null ? " " + e.Id : "")} · {e.Utc.ToLocalTime():MM-dd HH:mm}";
            }
        return null;
    }

    private static Dictionary<string, Event> _found = new();
    private static Dictionary<string, DateTime>? _mentioned;
    private static DateTime _asked = DateTime.MinValue;
    private static int _busy;

    private static string StatePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShardling", "health.json");

    /// <summary>Whether <paramref name="tag"/> has an event newer than the last line said about it.</summary>
    public static bool Fresh(string tag)
    {
        if (!Volatile.Read(ref _found).TryGetValue(tag, out var e)) return false;
        lock (Kinds) return e.Utc > (Mentioned().TryGetValue(tag, out var said) ? said : DateTime.MinValue);
    }

    /// <summary>A line about <paramref name="tags"/> was said: those events count as mentioned.</summary>
    public static void Said(IEnumerable<string> tags)
    {
        var found = Volatile.Read(ref _found);
        lock (Kinds)
        {
            var mentioned = Mentioned();
            bool changed = false;
            foreach (var tag in tags)
                if (found.TryGetValue(tag, out var e)) { mentioned[tag] = e.Utc; changed = true; }
            if (changed) Save(mentioned);
        }
    }

    /// <summary>Read the logs in the background if the last read is over half an hour old.</summary>
    public static void Refresh()
    {
        if (DateTime.UtcNow - _asked < Every || Interlocked.Exchange(ref _busy, 1) == 1) return;
        _asked = DateTime.UtcNow;
        _ = Task.Run(() =>
        {
            try { Volatile.Write(ref _found, Scan(null)); }
            finally { Volatile.Write(ref _busy, 0); }
        });
    }

    /// <summary>The newest event of each kind, within its own window or within <paramref name="within"/> if given.</summary>
    internal static Dictionary<string, Event> Scan(TimeSpan? within)
    {
        var found = new Dictionary<string, Event>();
        foreach (var k in Kinds)
        {
            long ms = (long)(within ?? k.Within).TotalMilliseconds;
            string query = $"*[System[{k.Filter} and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
            if (Newest(k.Channel, query) is { } e) found[k.Tag] = e;
        }
        return found;
    }

    /// <summary>Check the queries: the newest event of each kind in the last 30 days, written to <paramref name="path"/>.</summary>
    internal static void Dump(string path)
    {
        var lines = new List<string>();
        foreach (var (tag, e) in Scan(TimeSpan.FromDays(30)))
            lines.Add($"{tag}\t{e.Utc.ToLocalTime():yyyy-MM-dd HH:mm}\t{e.Provider} {e.Id}\t{e.Data}");
        if (lines.Count == 0) lines.Add("(none in 30 days)");
        File.WriteAllLines(path, lines);
    }

    private static Event? Newest(string channel, string query)
    {
        IntPtr results = EvtQuery(IntPtr.Zero, channel, query, QueryChannelPath | QueryReverseDirection);
        if (results == IntPtr.Zero) return null;  // no such log, or not allowed to read it
        try
        {
            var events = new IntPtr[1];
            if (!EvtNext(results, 1, events, 5000, 0, out int got) || got == 0) return null;
            try { return Parse(Render(events[0])); }
            finally { EvtClose(events[0]); }
        }
        finally { EvtClose(results); }
    }

    /// <summary>The event as XML: asked once for the size, then again into a buffer that big.</summary>
    private static string? Render(IntPtr ev)
    {
        EvtRender(IntPtr.Zero, ev, RenderEventXml, 0, null, out int used, out _);
        if (used <= 0) return null;
        var buf = new char[(used + 1) / 2];
        if (!EvtRender(IntPtr.Zero, ev, RenderEventXml, buf.Length * 2, buf, out used, out _)) return null;
        return new string(buf, 0, used / 2).TrimEnd('\0');
    }

    private static Event? Parse(string? xml)
    {
        if (xml == null) return null;
        try
        {
            XNamespace ns = "http://schemas.microsoft.com/win/2004/08/events/event";
            var root = XElement.Parse(xml);
            var sys = root.Element(ns + "System");
            string? time = sys?.Element(ns + "TimeCreated")?.Attribute("SystemTime")?.Value;
            if (!DateTime.TryParse(time, null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var utc)) return null;
            string? data = root.Element(ns + "EventData")?.Element(ns + "Data")?.Value;
            return new Event(utc, data, sys?.Element(ns + "Provider")?.Attribute("Name")?.Value, sys?.Element(ns + "EventID")?.Value);
        }
        catch (XmlException) { return null; }
    }

    private static Dictionary<string, DateTime> Mentioned()
    {
        if (_mentioned != null) return _mentioned;
        try
        {
            if (File.Exists(StatePath))
                return _mentioned = JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(StatePath)) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return _mentioned = new();
    }

    private static void Save(Dictionary<string, DateTime> mentioned)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(mentioned));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private const int QueryChannelPath = 0x1, QueryReverseDirection = 0x200;  // newest first
    private const int RenderEventXml = 1;

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr EvtQuery(IntPtr session, string path, string query, int flags);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtNext(IntPtr resultSet, int eventsSize, [Out] IntPtr[] events, int timeout, int flags, out int returned);

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtRender(IntPtr context, IntPtr fragment, int flags, int bufferSize, [Out] char[]? buffer, out int bufferUsed, out int propertyCount);

    [DllImport("wevtapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtClose(IntPtr handle);
}
