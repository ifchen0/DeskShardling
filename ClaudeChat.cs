using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeskShardling;

/// <summary>One line of the conversation as the chat window shows it.</summary>
internal sealed class ChatEntry
{
    public required int Id;
    public required ChatKind Kind;
    public string Text = "";
    public bool Dirty = true;                           // changed since the window last drew it
    // A permission request: what to answer, and whether it has been answered.
    public string? RequestId;
    public JsonNode? Input;
    public string? Answer;
}

internal enum ChatKind { User, Assistant, Step, Permission, Error, Info }

/// <summary>
/// A conversation with Claude Code through its CLI, run in stream-json mode with the user's own settings
/// (CLAUDE.md, skills, MCP servers, hooks), in a folder of its own so its sessions and memory stay together.
/// The process lives only while it is in use: it starts with the first message, and quits after a few
/// quiet minutes (the prompt cache has expired by then anyway); the next message resumes the same
/// session. Tool calls the user's settings don't already allow come back as permission requests, answered
/// from the chat window. Output is read on a background thread and handled on the UI thread in
/// <see cref="Pump"/>.
/// </summary>
internal sealed class ClaudeChat : IDisposable
{
    private const double IdleQuit = 300;                // seconds without a turn running before the CLI quits

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShardling", "Chat");

    private readonly Action _wake;
    private readonly ConcurrentQueue<string?> _lines = new();   // null: the process ended
    private Process? _process;
    private readonly StringBuilder _stderr = new();
    private double _quietSince = double.NegativeInfinity;
    private ChatEntry? _streaming;                      // the assistant text being streamed in
    private int _nextId;

    public List<ChatEntry> Entries { get; } = new();
    public string? SessionId { get; private set; }
    public bool Busy { get; private set; }
    public bool Running => _process != null;
    /// <summary>Something changed that the window should show: entries, or busy state.</summary>
    public bool Changed;
    /// <summary>The session id changed (a new one began): to be saved.</summary>
    public bool SessionChanged;

    public ClaudeChat(Action wake, string? sessionId)
    {
        _wake = wake;
        SessionId = sessionId;
    }

    /// <summary>Send a message, starting (or resuming) the CLI first if it isn't running.</summary>
    public void Send(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        if (_process == null && !Start()) return;
        Add(ChatKind.User, text);
        Write(new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = text },
        });
        Busy = true;
        Changed = true;
    }

    /// <summary>Stop the turn under way, as Esc does in the terminal.</summary>
    public void Interrupt()
    {
        if (_process == null || !Busy) return;
        Write(new JsonObject
        {
            ["type"] = "control_request",
            ["request_id"] = Guid.NewGuid().ToString("N"),
            ["request"] = new JsonObject { ["subtype"] = "interrupt" },
        });
    }

    /// <summary>Answer a permission request shown in the window.</summary>
    public void Answer(int entryId, bool allow)
    {
        var e = Entries.Find(x => x.Id == entryId);
        if (e is not { Kind: ChatKind.Permission, Answer: null, RequestId: { } rid } || _process == null) return;
        e.Answer = allow ? "Allowed" : "Denied";
        e.Dirty = Changed = true;
        JsonObject response = allow
            ? new JsonObject { ["behavior"] = "allow", ["updatedInput"] = e.Input?.DeepClone() ?? new JsonObject() }
            : new JsonObject { ["behavior"] = "deny", ["message"] = "The user declined this action." };
        Write(new JsonObject
        {
            ["type"] = "control_response",
            ["response"] = new JsonObject { ["subtype"] = "success", ["request_id"] = rid, ["response"] = response },
        });
    }

    /// <summary>Forget this conversation: the next message starts a new session.</summary>
    public void NewChat()
    {
        Stop();
        Entries.Clear();
        _streaming = null;
        SessionId = null;
        SessionChanged = Changed = true;
    }

    /// <summary>Switch to an earlier session from the history: its conversation is shown, the next message continues it.</summary>
    public void Open(string sessionId)
    {
        if (sessionId == SessionId && Entries.Count > 0) return;
        Stop();
        Entries.Clear();
        _streaming = null;
        SessionId = sessionId;
        SessionChanged = Changed = true;
        LoadTranscript();
    }

    /// <summary>Show the saved session's conversation, read back from its transcript, if not shown yet.</summary>
    public void LoadTranscript()
    {
        if (Entries.Count > 0 || SessionId == null) return;
        foreach (var (kind, text) in ChatTranscript.Read(SessionId)) Add(kind, text);
        if (Entries.Count > 0) Add(ChatKind.Info, "Earlier in this chat. New messages continue it.");
        Changed = true;
    }

    /// <summary>On the UI thread: take what the CLI wrote, and quit it once it has been quiet long enough.</summary>
    public void Pump(double t)
    {
        while (_lines.TryDequeue(out var line))
        {
            if (line == null) { Ended(); continue; }
            try { Handle(line); }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        }
        bool waiting = Entries.Exists(e => e is { Kind: ChatKind.Permission, Answer: null });
        if (Busy || waiting) _quietSince = t;
        else if (_process != null && t - _quietSince > IdleQuit) Stop();
    }

    private bool Start()
    {
        if (ClaudePicks.CliPath is not { } cli)
        {
            Add(ChatKind.Error, "Claude Code's CLI is not on the PATH.");
            return false;
        }
        Directory.CreateDirectory(Folder);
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
        var args = new List<string>
        {
            "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
            "--include-partial-messages", "--setting-sources", "user,project,local",
            "--permission-prompt-tool", "stdio",
            "--disallowedTools", "AskUserQuestion",     // no UI for its questions yet: Claude asks in text
        };
        if (SessionId != null) { args.Add("--resume"); args.Add(SessionId); }
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            var p = Process.Start(psi) ?? throw new InvalidOperationException("no process");
            _process = p;
            _stderr.Clear();
            new Thread(() => ReadOut(p)) { IsBackground = true, Name = "chat stdout" }.Start();
            new Thread(() => ReadErr(p)) { IsBackground = true, Name = "chat stderr" }.Start();
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Add(ChatKind.Error, $"Couldn't start Claude Code: {e.Message}");
            return false;
        }
    }

    private void ReadOut(Process p)
    {
        try
        {
            string? line;
            while ((line = p.StandardOutput.ReadLine()) != null)
            {
                _lines.Enqueue(line);
                _wake();
            }
        }
        catch (IOException) { }
        _lines.Enqueue(null);
        _wake();
    }

    private void ReadErr(Process p)
    {
        try
        {
            string? line;
            while ((line = p.StandardError.ReadLine()) != null)
                lock (_stderr)
                {
                    _stderr.AppendLine(line);
                    if (_stderr.Length > 4000) _stderr.Remove(0, _stderr.Length - 4000);
                }
        }
        catch (IOException) { }
    }

    private void Write(JsonObject message)
    {
        if (_process == null) return;
        try
        {
            _process.StandardInput.WriteLine(message.ToJsonString());
            _process.StandardInput.Flush();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException) { }
    }

    /// <summary>The process ended: on its own (an error, most likely, if a turn was running) or because it was stopped.</summary>
    private void Ended()
    {
        if (_process == null) return;
        bool unexpected = Busy;
        _process.Dispose();
        _process = null;
        Busy = false;
        _streaming = null;
        foreach (var e in Entries)
            if (e is { Kind: ChatKind.Permission, Answer: null }) { e.Answer = "Cancelled"; e.Dirty = true; }
        if (unexpected)
        {
            string err;
            lock (_stderr) err = _stderr.ToString().Trim();
            Add(ChatKind.Error, err.Length > 0 ? $"Claude Code stopped: {err}" : "Claude Code stopped.");
        }
        Changed = true;
    }

    /// <summary>Quit the CLI: closing its input ends it once it is done; a stuck one is killed.</summary>
    private void Stop()
    {
        if (_process is not { } p) return;
        try { p.StandardInput.Close(); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
        if (!p.WaitForExit(3000))
            try { p.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        Busy = false;                                   // what follows is a quiet end, not an error
        Ended();
    }

    private void Handle(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var e = doc.RootElement;
        switch (Str(e, "type"))
        {
            case "system" when Str(e, "subtype") == "init":
                if (Str(e, "session_id") is { } id && id != SessionId)
                {
                    SessionId = id;
                    SessionChanged = true;
                }
                break;

            case "stream_event" when e.TryGetProperty("event", out var ev):
                if (Str(ev, "type") == "content_block_delta" && ev.TryGetProperty("delta", out var d) &&
                    Str(d, "type") == "text_delta" && Str(d, "text") is { } chunk)
                {
                    _streaming ??= Add(ChatKind.Assistant, "");
                    _streaming.Text += chunk;
                    _streaming.Dirty = Changed = true;
                }
                break;

            case "assistant" when e.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var content) &&
                                  content.ValueKind == JsonValueKind.Array:
                foreach (var b in content.EnumerateArray())
                {
                    switch (Str(b, "type"))
                    {
                        case "text":
                            // The whole block, as streamed: it settles the text and ends that entry.
                            var entry = _streaming ?? Add(ChatKind.Assistant, "");
                            entry.Text = Str(b, "text") ?? entry.Text;
                            entry.Dirty = Changed = true;
                            _streaming = null;
                            break;
                        case "tool_use":
                            _streaming = null;
                            var input = b.TryGetProperty("input", out var inp) ? inp : default;
                            if (ToyWindow.StepLine(Str(b, "name") ?? "", input) is { } step) Add(ChatKind.Step, step);
                            break;
                    }
                }
                break;

            case "control_request" when e.TryGetProperty("request", out var req):
                if (Str(req, "subtype") == "can_use_tool")
                {
                    string tool = Str(req, "display_name") ?? Str(req, "tool_name") ?? "a tool";
                    var input = req.TryGetProperty("input", out var inp) ? inp : default;
                    string what = Str(req, "description") ?? ToyWindow.StepLine(Str(req, "tool_name") ?? "", input) ?? "";
                    string detail = input.ValueKind == JsonValueKind.Object && Str(input, "command") is { } cmd ? cmd : "";
                    var p = Add(ChatKind.Permission, $"{tool}\n{what}\n{detail}".TrimEnd());
                    p.RequestId = Str(e, "request_id");
                    p.Input = input.ValueKind == JsonValueKind.Undefined ? null : JsonNode.Parse(input.GetRawText());
                }
                else if (Str(e, "request_id") is { } rid)
                    Write(new JsonObject
                    {
                        ["type"] = "control_response",
                        ["response"] = new JsonObject { ["subtype"] = "success", ["request_id"] = rid, ["response"] = new JsonObject() },
                    });
                break;

            case "result":
                Busy = false;
                _streaming = null;
                if (e.TryGetProperty("is_error", out var isErr) && isErr.ValueKind == JsonValueKind.True)
                    Add(ChatKind.Error, Str(e, "result") ?? Str(e, "subtype") ?? "The turn ended with an error.");
                Changed = true;
                break;
        }
    }

    private ChatEntry Add(ChatKind kind, string text)
    {
        var e = new ChatEntry { Id = ++_nextId, Kind = kind, Text = text };
        Entries.Add(e);
        Changed = true;
        return e;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public void Dispose() => Stop();
}

/// <summary>A saved session's conversation, read back from the transcript Claude Code keeps for it.</summary>
internal static class ChatTranscript
{
    private static string ProjectsRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

    /// <summary>
    /// The chat folder's sessions, newest first, titled by their first message. Claude Code names a folder's
    /// transcript directory after its path with every character but letters and digits made a dash.
    /// </summary>
    public static List<(string id, string title, DateTime when)> List(string folder, int max = 60)
    {
        var result = new List<(string, string, DateTime)>();
        var dir = Path.Combine(ProjectsRoot, new string(folder.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()));
        FileInfo[] files;
        try { files = new DirectoryInfo(dir).GetFiles("*.jsonl"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return result; }
        foreach (var f in files.OrderByDescending(f => f.LastWriteTime).Take(max))
        {
            string? title = FirstMessage(f.FullName);
            if (title != null) result.Add((Path.GetFileNameWithoutExtension(f.Name), title, f.LastWriteTime));
        }
        return result;
    }

    /// <summary>The first thing the user typed in a transcript, on one line; null if there is none (nothing was said).</summary>
    private static string? FirstMessage(string file)
    {
        try
        {
            using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            string? line;
            for (int n = 0; n < 400 && (line = reader.ReadLine()) != null; n++)
            {
                if (!line.Contains("\"type\":\"user\"")) continue;
                foreach (var (kind, text) in Parse(line))
                    if (kind == ChatKind.User)
                    {
                        var one = text.ReplaceLineEndings(" ").Trim();
                        return one.Length > 80 ? one[..79] + "…" : one;
                    }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    public static List<(ChatKind kind, string text)> Read(string sessionId)
    {
        var result = new List<(ChatKind, string)>();
        var root = ProjectsRoot;
        string? file;
        try
        {
            file = Directory.Exists(root)
                ? Directory.EnumerateFiles(root, sessionId + ".jsonl", SearchOption.AllDirectories).FirstOrDefault()
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { file = null; }
        if (file == null) return result;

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
                if (text.Length > 0 && !text.StartsWith('<')) result.Add((ChatKind.User, text));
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
