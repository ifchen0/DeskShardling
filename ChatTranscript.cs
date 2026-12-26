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
                    foreach (var (kind, text, _) in Parse(line))
                        if (kind is ChatKind.User or ChatKind.Opening)
                        {
                            // A chat begun from a bubble is known by the bubble's line rather than the reply to it.
                            first = kind == ChatKind.Opening && ChatOpening.TryParse(text, out var o, out _) ? o.Said
                                : text.Length > 0 ? text : "[Image]";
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

    /// <summary>
    /// The chat folder's sessions now in the Recycle Bin, most recently deleted first, titled as <see cref="List"/>
    /// titles them. Found by the bin's $I records, which hold each item's original path; its $R twin is the file.
    /// One entry per session (the latest copy, as <see cref="Restore"/> takes), and none for a session back in
    /// its place already (restored from Explorer, say): restoring it could do nothing.
    /// </summary>
    public static List<(string id, string title, DateTime deleted)> Deleted(string folder, int max = 60)
    {
        var result = new List<(string, string, DateTime)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dir = DirectoryFor(folder);
        foreach (var (info, original, deleted) in BinRecords(dir, "$I*.jsonl").OrderByDescending(r => r.deleted))
        {
            if (result.Count >= max) break;
            var data = RecycledTwin(info);
            if (!File.Exists(data) || File.Exists(original)) continue;
            string id = Path.GetFileNameWithoutExtension(original);
            if (!seen.Add(id)) continue;
            string? title;
            lock (Titles) Titles.TryGetValue(id, out title);
            title ??= Title(data, id);
            if (title != null) result.Add((id, title, deleted));
        }
        return result;
    }

    /// <summary>
    /// Put a deleted session back where it was: its transcript and its subagents' folder, the latest copy of
    /// each in the bin. Nothing is overwritten: a part whose place is taken stays in the bin.
    /// </summary>
    public static void Restore(string folder, string sessionId)
    {
        if (sessionId.Length == 0 || sessionId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || sessionId.Contains("..")) return;
        var dir = DirectoryFor(folder);
        foreach (var (target, pattern) in new[] { (Path.Combine(dir, sessionId + ".jsonl"), "$I*.jsonl"), (Path.Combine(dir, sessionId), "$I??????") })
        {
            var latest = BinRecords(dir, pattern).Where(r => string.Equals(r.original, target, StringComparison.OrdinalIgnoreCase))
                                        .OrderByDescending(r => r.deleted).FirstOrDefault();
            if (latest.info == null || File.Exists(target) || Directory.Exists(target)) continue;
            var data = RecycledTwin(latest.info);
            try
            {
                if (File.Exists(data)) File.Move(data, target);
                else if (Directory.Exists(data)) Directory.Move(data, target);
                else continue;
                File.Delete(latest.info);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The bin's $R file (or folder) that a $I record describes.</summary>
    private static string RecycledTwin(string info) =>
        Path.Combine(Path.GetDirectoryName(info)!, "$R" + Path.GetFileName(info)[2..]);

    /// <summary>
    /// The current user's Recycle Bin records, on the drive of <paramref name="dir"/>, for items deleted from it.
    /// A record keeps its item's extension, so <paramref name="pattern"/> narrows a bin of tens of thousands to a few.
    /// </summary>
    private static IEnumerable<(string info, string original, DateTime deleted)> BinRecords(string dir, string pattern)
    {
        string? sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
        if (sid == null || Path.GetPathRoot(dir) is not { Length: > 0 } root) yield break;
        string[] infos;
        try { infos = Directory.GetFiles(Path.Combine(root, "$Recycle.Bin", sid), pattern); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
        var prefix = dir.TrimEnd('\\') + '\\';
        foreach (var info in infos)
            if (ReadRecord(info) is { } r && r.original.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                r.original.IndexOf('\\', prefix.Length) < 0)
                yield return (info, r.original, r.deleted);
    }

    /// <summary>
    /// A $I record: version (8 bytes), size (8), deletion time as FILETIME (8), then the original path. Version 1
    /// (Vista to 8.1) holds it in 260 UTF-16 characters; version 2 (Windows 10 on) puts its length (4) first.
    /// </summary>
    private static (string original, DateTime deleted)? ReadRecord(string info)
    {
        try
        {
            var b = File.ReadAllBytes(info);
            if (b.Length < 28) return null;
            long version = BitConverter.ToInt64(b, 0);
            var deleted = DateTime.FromFileTime(BitConverter.ToInt64(b, 16));
            string path;
            if (version == 2)
            {
                int chars = BitConverter.ToInt32(b, 24);
                if (chars <= 0 || 28 + chars * 2 > b.Length) return null;
                path = System.Text.Encoding.Unicode.GetString(b, 28, chars * 2);
            }
            else if (version == 1) path = System.Text.Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24));
            else return null;
            int end = path.IndexOf('\0');
            return (end >= 0 ? path[..end] : path, deleted);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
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

    public static List<(ChatKind kind, string text, List<string>? images)> Read(string folder, string sessionId)
    {
        var result = new List<(ChatKind, string, List<string>?)>();
        var file = Path.Combine(DirectoryFor(folder), sessionId + ".jsonl");
        if (!File.Exists(file)) return result;

        IEnumerable<string> lines;
        try { lines = File.ReadAllLines(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return result; }
        foreach (var line in lines) result.AddRange(Parse(line));
        return result;
    }

    /// <summary>
    /// What one transcript line holds for the chat: the user's words (and the images they pasted, as data URLs),
    /// Claude's text, its steps.
    /// </summary>
    internal static List<(ChatKind kind, string text, List<string>? images)> Parse(string line)
    {
        var result = new List<(ChatKind, string, List<string>?)>();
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
                List<string>? images = null;
                if (c.ValueKind == JsonValueKind.Array)
                    foreach (var ib in c.EnumerateArray())
                        if (ib.TryGetProperty("type", out var ibt) && ibt.GetString() == "image" && ib.TryGetProperty("source", out var src) &&
                            src.TryGetProperty("type", out var st) && st.GetString() == "base64")
                            (images ??= new()).Add($"data:{src.GetProperty("media_type").GetString()};base64,{src.GetProperty("data").GetString()}");
                if (ChatOpening.TryParse(text, out _, out var reply))
                {
                    result.Add((ChatKind.Opening, text, null));
                    result.Add((ChatKind.User, reply, images));
                }
                else if ((text.Length > 0 && !text.StartsWith('<')) || images != null) result.Add((ChatKind.User, text, images));
            }
            else if (c.ValueKind == JsonValueKind.Array)
                foreach (var b in c.EnumerateArray())
                {
                    string? bt = b.TryGetProperty("type", out var x) ? x.GetString() : null;
                    if (bt == "text" && b.GetProperty("text").GetString() is { Length: > 0 } text) result.Add((ChatKind.Assistant, text, null));
                    else if (bt == "tool_use" && ToyWindow.StepLine(b.GetProperty("name").GetString() ?? "",
                                 b.TryGetProperty("input", out var inp) ? inp : default) is { } step)
                        result.Add((ChatKind.Step, step, null));
                }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { }
        return result;
    }
}
