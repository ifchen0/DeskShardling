using System.IO;
using System.Text.Json;

namespace DeskShardling;

/// <summary>A saved session's conversation, read back from the transcript Claude Code keeps for it.</summary>
internal static class ChatTranscript
{
    private static string ProjectsRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

    // Titles Claude Code gave sessions, by session id: they don't change, so each transcript is searched once.
    private static readonly Dictionary<string, string> Titles = new();

    /// <summary>The chat folder's sessions, newest first, titled as Claude Code titled them (else by their first message).</summary>
    public static List<(string id, string title, DateTime when)> List(string folder, int max = 60)
    {
        var result = new List<(string, string, DateTime)>();
        var dir = DirectoryFor(folder);
        FileInfo[] files;
        try { files = new DirectoryInfo(dir).GetFiles("*.jsonl"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return result; }
        foreach (var f in files.OrderByDescending(f => f.LastWriteTime).Take(max))
        {
            string id = Path.GetFileNameWithoutExtension(f.Name);
            string? title;
            lock (Titles) Titles.TryGetValue(id, out title);
            title ??= Title(f.FullName, id);
            if (title != null) result.Add((id, title, f.LastWriteTime));
        }
        return result;
    }

    /// <summary>
    /// A transcript's title: the one the user gave it, else the one Claude Code wrote after the first turn
    /// (both are lines of their own, written again each turn), else the first thing the user typed, on one
    /// line. Null if nothing was said.
    /// </summary>
    private static string? Title(string file, string id)
    {
        string? first = null, ai = null, custom = null;
        try
        {
            using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            string? line;
            for (int n = 0; n < 400 && custom == null && (line = reader.ReadLine()) != null; n++)
            {
                if (line.Contains("\"type\":\"custom-title\"")) custom = TitleIn(line, "customTitle");
                else if (ai == null && line.Contains("\"type\":\"ai-title\"")) ai = TitleIn(line, "aiTitle");
                else if (first == null && line.Contains("\"type\":\"user\""))
                    foreach (var (kind, text) in Parse(line))
                        if (kind is ChatKind.User or ChatKind.Opening)
                        {
                            // A chat begun from a bubble is known by the bubble's line rather than the reply to it.
                            first = kind == ChatKind.Opening && ChatOpening.TryParse(text, out var o, out _) ? o.Said : text;
                            break;
                        }
                if (ai != null && first != null) break;  // enough: a title given later (renamed elsewhere) is missed
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if ((custom ?? ai) is { } given)
        {
            lock (Titles) Titles[id] = OneLine(given);
            return OneLine(given);
        }
        return first == null ? null : OneLine(first);
    }

    private static string OneLine(string text)
    {
        var one = text.ReplaceLineEndings(" ").Trim();
        return one.Length > 80 ? one[..79] + "…" : one;
    }

    private static string? TitleIn(string line, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String &&
                   v.GetString() is { Length: > 0 } s ? s : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Move a session's transcript (and its subagents' folder) to the Recycle Bin, without asking.</summary>
    public static void Delete(string folder, string sessionId)
    {
        if (sessionId.Length == 0 || sessionId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || sessionId.Contains("..")) return;
        var dir = DirectoryFor(folder);
        var paths = new[] { Path.Combine(dir, sessionId + ".jsonl"), Path.Combine(dir, sessionId) }
            .Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
        if (paths.Count == 0) return;
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = string.Join('\0', paths) + '\0',   // the marshaller adds the final null of the double-null list
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
        };
        SHFileOperation(ref op);
    }

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd; public uint wFunc; public string pFrom; public string? pTo; public ushort fFlags;
        public int fAnyOperationsAborted; public IntPtr hNameMappings; public string? lpszProgressTitle;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    /// <summary>Where Claude Code keeps a folder's transcripts: its path with every character but letters and digits made a dash.</summary>
    private static string DirectoryFor(string folder) =>
        Path.Combine(ProjectsRoot, new string(folder.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()));

    public static List<(ChatKind kind, string text)> Read(string folder, string sessionId)
    {
        var result = new List<(ChatKind, string)>();
        var file = Path.Combine(DirectoryFor(folder), sessionId + ".jsonl");
        if (!File.Exists(file)) return result;

        IEnumerable<string> lines;
        try { lines = File.ReadAllLines(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return result; }
        foreach (var line in lines) result.AddRange(Parse(line));
        return result;
    }

    /// <summary>What one transcript line holds for the chat: the user's words, Claude's text, its steps.</summary>
    private static List<(ChatKind kind, string text)> Parse(string line)
    {
        var result = new List<(ChatKind, string)>();
        try
        {
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            string? type = e.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (type is not ("user" or "assistant") || !e.TryGetProperty("message", out var m)) return result;
            if (e.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True) return result;
            if (!m.TryGetProperty("content", out var c)) return result;
            if (type == "user")
            {
                // What the user typed: a string, or text blocks (tool results are the CLI's, not theirs).
                string text = c.ValueKind == JsonValueKind.String ? c.GetString() ?? ""
                    : c.ValueKind == JsonValueKind.Array
                        ? string.Join("\n", c.EnumerateArray().Where(b => b.TryGetProperty("type", out var bt) && bt.GetString() == "text")
                                             .Select(b => b.GetProperty("text").GetString()))
                        : "";
                if (ChatOpening.TryParse(text, out _, out var reply))
                {
                    result.Add((ChatKind.Opening, text));
                    result.Add((ChatKind.User, reply));
                }
                else if (text.Length > 0 && !text.StartsWith('<')) result.Add((ChatKind.User, text));
            }
            else if (c.ValueKind == JsonValueKind.Array)
                foreach (var b in c.EnumerateArray())
                {
                    string? bt = b.TryGetProperty("type", out var x) ? x.GetString() : null;
                    if (bt == "text" && b.GetProperty("text").GetString() is { Length: > 0 } text) result.Add((ChatKind.Assistant, text));
                    else if (bt == "tool_use" && ToyWindow.StepLine(b.GetProperty("name").GetString() ?? "",
                                 b.TryGetProperty("input", out var inp) ? inp : default) is { } step)
                        result.Add((ChatKind.Step, step));
                }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { }
        return result;
    }
}
