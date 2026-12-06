using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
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
    // The bubble a chat began with: the note line a remark was about, and the note's path.
    public string? About;
    public string? Note;
}

internal enum ChatKind { User, Assistant, Step, Permission, Error, Info, Opening }

/// <summary>
/// A conversation with Claude Code through its CLI, run in stream-json mode with the user's own settings
/// (CLAUDE.md, skills, MCP servers, hooks), in a folder of its own so its sessions and memory stay together.
/// The process lives only while it is in use: it starts when the chat window opens (to list the commands
/// for "/", and so the first answer comes sooner) or with a message, and quits after a few quiet minutes
/// (the prompt cache has expired by then anyway); the next message resumes the same session. Tool calls
/// the user's settings don't already allow come back as permission requests, answered from the chat
/// window. Output is read on a background thread and handled on the UI thread in <see cref="Pump"/>;
/// each process run has a number, so anything a stopped one still had to say is dropped.
/// </summary>
internal sealed class ClaudeChat : IDisposable
{
    private const double IdleQuit = 300;                // seconds without a turn running before the CLI quits
    private const string InitRequest = "ds-init";       // our initialize request: its answer lists the commands
    private const string UsageRequest = "ds-usage";     // our get_usage request: the plan's limits, without a message
    private const double UsageReask = 60;               // seconds before the limits are asked for again

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShardling", "Chat");

    private readonly Action _wake;
    private readonly ConcurrentQueue<(int run, string? line)> _lines = new();  // null line: that run's process ended
    private Process? _process;
    private int _run;                                   // the current process's number (UI thread only)
    private readonly StringBuilder _stderr = new();
    private double _quietSince = double.NegativeInfinity;
    private ChatEntry? _streaming;                      // the assistant text being streamed in
    private int _nextId;
    private double _usageAskedAt = double.NegativeInfinity;
    private int _turns;                                 // messages sent whose turn hasn't ended (more queue while one runs)
    private string? _permissionArrived;                 // the tool of a permission request not yet announced
    private Process? _login;                            // "claude auth login" in a console of its own
    private volatile bool _loginEnded;                  // set on its exit (a pool thread); handled in Pump
    private ChatOpening? _opening;                      // the bubble this chat began with, not yet sent to Claude

    public List<ChatEntry> Entries { get; } = new();
    public string? SessionId { get; private set; }
    public bool Busy => _turns > 0;
    /// <summary>The CLI's commands for "/" (skills included): name, description, argument hint. Kept for the run.</summary>
    public List<(string name, string description, string hint)> Commands { get; } = new();
    /// <summary>Something changed that the window should show: entries, or busy state.</summary>
    public bool Changed;
    /// <summary>The session id changed (a new one began): to be saved.</summary>
    public bool SessionChanged;
    /// <summary>The command list arrived: to be sent to the window.</summary>
    public bool CommandsChanged;
    /// <summary>The plan's usage limits as last reported (the CLI reports them when they change); null until then.</summary>
    public ChatLimits? Limits { get; private set; }
    /// <summary>Tokens the conversation takes of the model's context, as of the last reply; 0 when unknown.</summary>
    public long ContextUsed { get; private set; }
    public long ContextWindow { get; private set; }
    /// <summary>The limits or the context use changed: to be sent to the window.</summary>
    public bool UsageChanged;
    /// <summary>The CLI's guess at the next message, after a turn (not in a conversation's first turns); "" for none.</summary>
    public string Suggestion { get; private set; } = "";
    public bool SuggestionChanged;

    public ClaudeChat(Action wake, string? sessionId)
    {
        _wake = wake;
        SessionId = sessionId;
    }

    /// <summary>The tool a permission request just arrived for, once; null if none came since the last call.</summary>
    public string? TakePermissionArrived()
    {
        var tool = _permissionArrived;
        _permissionArrived = null;
        return tool;
    }

    /// <summary>Start the CLI ahead of the first message (the window opened), if it isn't running.</summary>
    /// <summary>Start the CLI ahead of the first message (it then reports the limits), or ask it for them afresh.</summary>
    public void Warm(double t)
    {
        if (_process != null) { RefreshUsage(t); return; }
        if (Start()) _usageAskedAt = t;
    }

    /// <summary>
    /// Ask the running CLI for the plan's limits, at most once a minute. A query, not a model call: it costs
    /// nothing, and it counts use made elsewhere too. Not worth starting the CLI for, so only while it runs.
    /// </summary>
    public void RefreshUsage(double t)
    {
        if (_process == null || t - _usageAskedAt < UsageReask) return;
        _usageAskedAt = t;
        AskUsage();
    }

    private void AskUsage() => Write(new JsonObject
    {
        ["type"] = "control_request",
        ["request_id"] = UsageRequest,
        ["request"] = new JsonObject { ["subtype"] = "get_usage" },
    });

    /// <summary>Send a message, starting (or resuming) the CLI first if it isn't running.</summary>
    public void Send(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        if (text.Equals("/login", StringComparison.OrdinalIgnoreCase))
        {
            // Print mode has no /login (it is the terminal's interactive sign-in): run the CLI's own instead.
            Add(ChatKind.User, text);
            Login();
            return;
        }
        if (_process == null && !Start()) return;
        Add(ChatKind.User, text);
        Suggest("");
        string content = text;
        if (_opening is { } o && !text.StartsWith('/'))    // a command can't follow it: the bubble waits for a message
        {
            content = o.Format() + "\n\n" + text;
            _opening = null;
        }
        Write(new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = content },
        });
        _turns++;
        Changed = true;
    }

    /// <summary>
    /// Sign in with "claude auth login" in a console window of its own (it opens the browser, and may ask for
    /// a code). When it ends the CLI is restarted with the next message, so it picks up the new credentials.
    /// </summary>
    private void Login()
    {
        if (_login != null) { Add(ChatKind.Info, "Signing in already: finish it in its window."); return; }
        if (ClaudePicks.CliPath is not { } cli)
        {
            Add(ChatKind.Error, "Claude Code's CLI is not on the PATH.");
            return;
        }
        var psi = new ProcessStartInfo(cli) { UseShellExecute = false, CreateNoWindow = false };
        psi.ArgumentList.Add("auth");
        psi.ArgumentList.Add("login");
        try
        {
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.Exited += (_, _) => { _loginEnded = true; _wake(); };
            p.Start();
            _login = p;
            Add(ChatKind.Info, "Signing in: follow the steps in the window that opened.");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Add(ChatKind.Error, $"Couldn't start the sign-in: {e.Message}");
        }
    }

    private void LoginEnded()
    {
        _loginEnded = false;
        if (_login is not { } p) return;
        _login = null;
        int code;
        try { code = p.ExitCode; }
        catch (InvalidOperationException) { code = -1; }
        p.Dispose();
        if (code == 0)
        {
            if (!Busy) Stop();                          // the next message starts it afresh, signed in
            Add(ChatKind.Info, "Signed in.");
        }
        else Add(ChatKind.Error, "The sign-in didn't finish. /login tries again.");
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
        _opening = null;
        ContextUsed = 0;
        Suggest("");
        UsageChanged = true;
        SessionId = null;
        SessionChanged = Changed = true;
    }

    /// <summary>Switch to an earlier session from the history: its conversation is shown, the next message continues it.</summary>
    public void Open(string sessionId)
    {
        if (sessionId == SessionId && Entries.Count > 0) return;
        Stop();
        Entries.Clear();
        _opening = null;
        ContextUsed = 0;
        Suggest("");
        UsageChanged = true;
        SessionId = sessionId;
        SessionChanged = Changed = true;
        LoadTranscript();
    }

    /// <summary>
    /// Begin the (blank) chat with a bubble's line, shown as said to the user. Claude gets it, with the note's
    /// path, ahead of the user's first message.
    /// </summary>
    public void Begin(ChatOpening opening)
    {
        _opening = opening;
        AddOpening(opening);
    }

    private void AddOpening(ChatOpening o)
    {
        var e = Add(ChatKind.Opening, o.Said);
        e.About = o.About;
        e.Note = o.Note;
    }

    /// <summary>Show the saved session's conversation, read back from its transcript, if not shown yet.</summary>
    public void LoadTranscript()
    {
        if (Entries.Count > 0 || SessionId == null) return;
        foreach (var (kind, text) in ChatTranscript.Read(Folder, SessionId))
            if (kind != ChatKind.Opening) Add(kind, text);
            else if (ChatOpening.TryParse(text, out var o, out _)) AddOpening(o);
        if (Entries.Count > 0) Add(ChatKind.Info, "Earlier in this chat. New messages continue it.");
        Changed = true;
    }

    /// <summary>On the UI thread: take what the CLI wrote, and quit it once it has been quiet long enough.</summary>
    public void Pump(double t)
    {
        if (_loginEnded) LoginEnded();
        while (_lines.TryDequeue(out var item))
        {
            if (item.run != _run) continue;             // from a process already stopped
            if (item.line == null) { Ended(); continue; }
            try { Handle(item.line); }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        }
        if (Busy || Waiting || double.IsPositiveInfinity(_quietSince)) _quietSince = t;   // infinity: just started
        else if (_process != null && t - _quietSince > IdleQuit) Stop();
    }

    /// <summary>A permission request is waiting for the user.</summary>
    public bool Waiting => Entries.Exists(e => e is { Kind: ChatKind.Permission, Answer: null });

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
            "--permission-mode", "auto",                // as VS Code runs it: only what auto mode won't pass is asked
            "--prompt-suggestions",                     // a next message to offer after each turn
            "--disallowedTools", "AskUserQuestion",     // no UI for its questions yet: Claude asks in text
        };
        if (SessionId != null) { args.Add("--resume"); args.Add(SessionId); }
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            var p = Process.Start(psi) ?? throw new InvalidOperationException("no process");
            _process = p;
            int run = ++_run;
            lock (_stderr) _stderr.Clear();
            _quietSince = double.PositiveInfinity;      // the idle clock starts at the first Pump
            new Thread(() => ReadOut(p, run)) { IsBackground = true, Name = "chat stdout" }.Start();
            new Thread(() => ReadErr(p)) { IsBackground = true, Name = "chat stderr" }.Start();
            Write(new JsonObject
            {
                ["type"] = "control_request",
                ["request_id"] = InitRequest,
                ["request"] = new JsonObject { ["subtype"] = "initialize" },
            });
            AskUsage();
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Add(ChatKind.Error, $"Couldn't start Claude Code: {e.Message}");
            return false;
        }
    }

    private void ReadOut(Process p, int run)
    {
        try
        {
            string? line;
            while ((line = p.StandardOutput.ReadLine()) != null)
            {
                _lines.Enqueue((run, line));
                _wake();
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        _lines.Enqueue((run, null));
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
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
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

    /// <summary>The process ended on its own: an error, most likely, if a turn was running.</summary>
    private void Ended()
    {
        if (_process == null) return;
        bool unexpected = Busy;
        _process.Dispose();
        _process = null;
        _run++;
        Settle();
        if (unexpected)
        {
            string err;
            lock (_stderr) err = _stderr.ToString().Trim();
            Add(ChatKind.Error, err.Length > 0 ? $"Claude Code stopped: {err}" : "Claude Code stopped.");
        }
    }

    /// <summary>No turn is running any more: questions left unanswered are void.</summary>
    private void Settle()
    {
        _turns = 0;
        _streaming = null;
        CancelWaiting();
        Changed = true;
    }

    private void CancelWaiting(string? requestId = null)
    {
        foreach (var e in Entries)
            if (e is { Kind: ChatKind.Permission, Answer: null } && (requestId == null || e.RequestId == requestId))
            {
                e.Answer = "Cancelled";
                e.Dirty = Changed = true;
            }
    }

    /// <summary>
    /// Quit the CLI without holding up the UI thread: closing its input ends an idle one; one still at work
    /// (or not gone within a few seconds) is killed. What it still writes belongs to an old run and is dropped.
    /// </summary>
    private void Stop(bool wait = false)
    {
        if (_process is not { } p) return;
        bool busy = Busy;
        _process = null;
        _run++;
        try { p.StandardInput.Close(); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
        void Finish()
        {
            try { if (busy || !p.WaitForExit(3000)) p.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            finally { p.Dispose(); }
        }
        if (wait) Finish(); else Task.Run(Finish);
        Settle();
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
                if (Str(e, "parent_tool_use_id") == null && m.TryGetProperty("usage", out var use) && use.ValueKind == JsonValueKind.Object)
                {
                    long used = Long(use, "input_tokens") + Long(use, "cache_creation_input_tokens") + Long(use, "cache_read_input_tokens");
                    if (used > 0 && used != ContextUsed) { ContextUsed = used; UsageChanged = true; }
                }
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
                if (Str(req, "subtype") == "can_use_tool" && Str(e, "request_id") is { } requestId)
                {
                    string tool = Str(req, "display_name") ?? Str(req, "tool_name") ?? "a tool";
                    var input = req.TryGetProperty("input", out var inp) ? inp : default;
                    string what = Str(req, "description") ?? ToyWindow.StepLine(Str(req, "tool_name") ?? "", input) ?? "";
                    string detail = input.ValueKind == JsonValueKind.Object && Str(input, "command") is { } cmd ? cmd : "";
                    var p = Add(ChatKind.Permission, $"{tool}\n{what}\n{detail}".TrimEnd());
                    p.RequestId = requestId;
                    p.Input = input.ValueKind == JsonValueKind.Undefined ? null : JsonNode.Parse(input.GetRawText());
                    _permissionArrived = tool;
                }
                else if (Str(e, "request_id") is { } rid)
                    Write(new JsonObject
                    {
                        ["type"] = "control_response",
                        ["response"] = new JsonObject { ["subtype"] = "success", ["request_id"] = rid, ["response"] = new JsonObject() },
                    });
                break;

            case "control_cancel_request":                // the CLI withdrew a question (an interrupt, say)
                if (Str(e, "request_id") is { } cancelled) CancelWaiting(cancelled);
                break;

            case "control_response" when e.TryGetProperty("response", out var resp) && Str(resp, "request_id") == InitRequest:
                if (resp.TryGetProperty("response", out var init) && init.ValueKind == JsonValueKind.Object &&
                    init.TryGetProperty("commands", out var cmds) && cmds.ValueKind == JsonValueKind.Array)
                {
                    Commands.Clear();
                    foreach (var c in cmds.EnumerateArray())
                        if (Str(c, "name") is { Length: > 0 } name)
                            Commands.Add((name, Str(c, "description") ?? "", Str(c, "argumentHint") ?? ""));
                    if (!Commands.Exists(c => c.name == "login"))  // print mode leaves it out; Send runs it
                        Commands.Add(("login", "Sign in to your Anthropic account (in a window of its own)", ""));
                    CommandsChanged = true;
                }
                break;

            case "control_response" when e.TryGetProperty("response", out var resp) && Str(resp, "request_id") == UsageRequest:
                if (resp.TryGetProperty("response", out var usage) && usage.ValueKind == JsonValueKind.Object &&
                    usage.TryGetProperty("rate_limits", out var limits) && limits.ValueKind == JsonValueKind.Object)
                {
                    Limits = ChatLimits.FromUsage(limits, Limits);
                    UsageChanged = true;
                }
                break;

            case "prompt_suggestion":
                if (_turns == 0) Suggest(Str(e, "suggestion") ?? "");   // one that lands after a new message is stale
                break;

            case "rate_limit_event" when e.TryGetProperty("rate_limit_info", out var info) && info.ValueKind == JsonValueKind.Object:
                Limits = ChatLimits.From(info, Limits);
                UsageChanged = true;
                break;

            case "result":
                if (e.TryGetProperty("modelUsage", out var models) && models.ValueKind == JsonValueKind.Object)
                    foreach (var model in models.EnumerateObject())
                        if (Long(model.Value, "contextWindow") is > 0 and var window && window != ContextWindow)
                        {
                            ContextWindow = window;
                            UsageChanged = true;
                        }
                _turns = Math.Max(0, _turns - 1);
                _streaming = null;
                if (_turns == 0) CancelWaiting();       // nothing left running to answer them
                if (e.TryGetProperty("is_error", out var isErr) && isErr.ValueKind == JsonValueKind.True)
                    Add(ChatKind.Error, Str(e, "result") ?? Str(e, "subtype") ?? "The turn ended with an error.");
                Changed = true;
                break;
        }
    }

    private void Suggest(string text)
    {
        text = text.Trim();
        if (text == Suggestion) return;
        Suggestion = text;
        SuggestionChanged = true;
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

    internal static long Long(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;

    /// <summary>The app is closing: end the CLI now rather than leave it behind.</summary>
    public void Dispose() => Stop(wait: true);
}

/// <summary>One usage window of the plan: the share used (0-1) and when it starts afresh.</summary>
internal readonly record struct ChatWindowUse(double Used, DateTimeOffset? Resets);

/// <summary>The plan's usage limits as the CLI reports them: the five-hour and seven-day windows.</summary>
internal sealed record ChatLimits(ChatWindowUse? FiveHour, ChatWindowUse? SevenDay, bool Rejected)
{
    /// <summary>The window nearer its limit: the one that would stop the chat first.</summary>
    public ChatWindowUse? Tighter =>
        FiveHour is { } f && SevenDay is { } s ? (f.Used >= s.Used ? f : s) : FiveHour ?? SevenDay;

    /// <summary>Read a rate_limit_event's info; a window it leaves out keeps its last value.</summary>
    public static ChatLimits From(JsonElement info, ChatLimits? previous)
    {
        ChatWindowUse? five = previous?.FiveHour, seven = previous?.SevenDay;
        if (info.TryGetProperty("unifiedWindows", out var windows) && windows.ValueKind == JsonValueKind.Object)
        {
            five = Window(windows, "five_hour") ?? five;
            seven = Window(windows, "seven_day") ?? seven;
        }
        else if (Use(info) is { } use)                  // only the window the status is about
        {
            string? type = info.TryGetProperty("rateLimitType", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (type == "five_hour") five = use;
            else if (type == "seven_day") seven = use;
        }
        bool rejected = info.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String && st.GetString() == "rejected";
        return new ChatLimits(five, seven, rejected);
    }

    /// <summary>
    /// Read get_usage's rate_limits: per window a percentage (utilization_precise when given) and an ISO reset
    /// time. A window set to null there (none on this plan) keeps its last value.
    /// </summary>
    public static ChatLimits FromUsage(JsonElement limits, ChatLimits? previous)
    {
        bool locked = false;
        ChatWindowUse? Read(string name, ChatWindowUse? last)
        {
            if (!limits.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object) return last;
            if (!w.TryGetProperty("utilization_precise", out var u) || u.ValueKind != JsonValueKind.Number)
                if (!w.TryGetProperty("utilization", out u) || u.ValueKind != JsonValueKind.Number) return last;
            if (w.TryGetProperty("locked_reason", out var lr) && lr.ValueKind == JsonValueKind.String) locked = true;
            DateTimeOffset? resets = w.TryGetProperty("resets_at", out var r) && r.ValueKind == JsonValueKind.String &&
                                     DateTimeOffset.TryParse(r.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null;
            return new ChatWindowUse(Math.Clamp(u.GetDouble() / 100, 0, 1), resets);
        }
        var five = Read("five_hour", previous?.FiveHour);
        var seven = Read("seven_day", previous?.SevenDay);
        return new ChatLimits(five, seven, locked);
    }

    private static ChatWindowUse? Window(JsonElement windows, string name) =>
        windows.TryGetProperty(name, out var w) ? Use(w) : null;

    private static ChatWindowUse? Use(JsonElement w)
    {
        if (w.ValueKind != JsonValueKind.Object || !w.TryGetProperty("utilization", out var u) || u.ValueKind != JsonValueKind.Number)
            return null;
        long at = ClaudeChat.Long(w, "resetsAt");
        return new ChatWindowUse(Math.Clamp(u.GetDouble(), 0, 1), at > 0 ? DateTimeOffset.FromUnixTimeSeconds(at) : null);
    }
}

/// <summary>
/// The speech bubble a chat began with: the line it said (a quote from the notes, or Claude's remark on one),
/// the note line a remark was about, and the note's path. It goes to Claude ahead of the user's first message
/// in a tagged block, so the transcript keeps it and the chat can show it again as the opening line.
/// </summary>
internal sealed partial record ChatOpening(string Said, string? About, string Note)
{
    private const string Open = "<desk-bubble", Close = "</desk-bubble>";

    public string Format()
    {
        var sb = new StringBuilder();
        sb.Append($"{Open} note=\"{Esc(Note)}\">\n");
        sb.Append("What a speech bubble on my desk just showed me; my reply follows.\n");
        if (About != null)
            sb.Append($"<note-line>{Esc(About)}</note-line>\n<your-remark>{Esc(Said)}</your-remark>\n");
        else sb.Append($"<note-line>{Esc(Said)}</note-line>\n");
        sb.Append(Close);
        return sb.ToString();
    }

    /// <summary>A message that begins with the block: the bubble, and what the user wrote after it.</summary>
    public static bool TryParse(string message, out ChatOpening opening, out string reply)
    {
        opening = null!;
        reply = "";
        if (!message.StartsWith(Open, StringComparison.Ordinal)) return false;
        int end = message.IndexOf(Close, StringComparison.Ordinal);
        if (end < 0) return false;
        string block = message[..end];
        var note = NoteAttr().Match(block);
        var line = Tagged("note-line", block);
        if (!note.Success || line == null) return false;
        var remark = Tagged("your-remark", block);
        opening = remark != null ? new ChatOpening(remark, line, Unesc(note.Groups[1].Value))
                                 : new ChatOpening(line, null, Unesc(note.Groups[1].Value));
        reply = message[(end + Close.Length)..].Trim();
        return true;
    }

    private static string? Tagged(string tag, string block)
    {
        int a = block.IndexOf($"<{tag}>", StringComparison.Ordinal);
        int b = block.IndexOf($"</{tag}>", StringComparison.Ordinal);
        return a < 0 || b < a ? null : Unesc(block[(a + tag.Length + 2)..b]);
    }

    private static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    private static string Unesc(string s) => s.Replace("&quot;", "\"").Replace("&gt;", ">").Replace("&lt;", "<").Replace("&amp;", "&");

    [System.Text.RegularExpressions.GeneratedRegex("^<desk-bubble note=\"([^\"]*)\">")]
    private static partial System.Text.RegularExpressions.Regex NoteAttr();
}

/// <summary>A saved session's conversation, read back from the transcript Claude Code keeps for it.</summary>
internal static class ChatTranscript
{
    private static string ProjectsRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

    /// <summary>The chat folder's sessions, newest first, titled by their first message.</summary>
    public static List<(string id, string title, DateTime when)> List(string folder, int max = 60)
    {
        var result = new List<(string, string, DateTime)>();
        var dir = DirectoryFor(folder);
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
                    if (kind is ChatKind.User or ChatKind.Opening)
                    {
                        // A chat begun from a bubble is known by the bubble's line rather than the reply to it.
                        var first = kind == ChatKind.Opening && ChatOpening.TryParse(text, out var o, out _) ? o.Said : text;
                        var one = first.ReplaceLineEndings(" ").Trim();
                        return one.Length > 80 ? one[..79] + "…" : one;
                    }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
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
