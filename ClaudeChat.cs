using System.Collections.Concurrent;
using System.Diagnostics;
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
    // The /mcp list: its rows as last built.
    public List<ChatMcpRow>? McpRows;
    // A user message: the images pasted with it, as data URLs.
    public List<string>? Images;
    // An Info line: a web page to open, shown after the text.
    public (string Url, string Label)? Link;
}

/// <summary>
/// One MCP server on the /mcp list: its state in words, and its buttons (action, label). Unused: a claude.ai
/// connector the account offers but the user never connected, listed only by name.
/// </summary>
internal sealed record ChatMcpRow(string Name, string State, List<(string Action, string Label)> Buttons, bool Unused);

internal enum ChatKind { User, Assistant, Step, Permission, Error, Info, Opening, Mcp }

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
    private const double BackgroundQuit = 3600;         // the same while background work runs: quitting ends that too
    private const string InitRequest = "ds-init";       // our initialize request: its answer lists the commands
    private const string UsageRequest = "ds-usage";     // our get_usage request: the plan's limits, without a message
    private const double UsageReask = 60;               // seconds before the limits are asked for again
    private const string McpStatusRequest = "ds-mcp-status";
    private const string McpActionRequest = "ds-mcp:"; // + action + ":" + server
    private const double McpPollGap = 3;                // seconds between MCP status asks while watching
    private const double McpWatchStart = 60;            // after /mcp or a button: until no server is still connecting
    private const string RemoteRequest = "ds-remote:";  // + a number: only the latest one's answer counts
    private const double McpWatchLogin = 180;           // after a sign-in began: while the browser may still finish it

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShardling", "Chat");

    private readonly Action _wake;
    private readonly ConcurrentQueue<(int run, string? line)> _lines = new();  // null line: that run's process ended
    private Process? _process;
    private int _run;                                   // the current process's number (UI thread only)
    private readonly StringBuilder _stderr = new();
    private double _quietSince = double.NegativeInfinity;
    private bool _backgroundWork;                       // commands or agents left running past their turn
    private bool _cliTurn;                              // a turn runs, one the CLI began itself (woken by that work) included
    private ChatEntry? _streaming;                      // the assistant text being streamed in
    private int _nextId;
    private double _usageAskedAt = double.NegativeInfinity;
    private int _turns;                                 // messages sent whose turn hasn't ended (more queue while one runs)
    private string? _permissionArrived;                 // the tool of a permission request not yet announced
    private Process? _login;                            // "claude auth login" in a console of its own
    private volatile bool _loginEnded;                  // set on its exit (a pool thread); handled in Pump
    private ChatOpening? _opening;                      // the bubble this chat began with, not yet sent to Claude
    // MCP servers as the CLI last reported them: name, status, error, transport, and whether it was never
    // set up (a claude.ai connector the account offers but the user never connected).
    private readonly List<(string name, string status, string? error, string transport, bool unused)> _mcp = new();
    private readonly Dictionary<string, string> _mcpPhase = new();   // a button's request under way: where it is
    private readonly Dictionary<string, string> _mcpNote = new();    // why the last one failed
    private double _mcpAskedAt = double.NegativeInfinity, _mcpWatchUntil, _mcpWatchWanted;
    // Remote Control (/rc): this conversation open on claude.ai too. Gone with the CLI; a chat it was turned on
    // for has it back as soon as the CLI runs again, before any message: claude.ai's copy is picked up where
    // it was left, and what was said here in between would be missing from it.
    private enum Remote { Off, Connecting, On, Reconnecting }
    private Remote _remote;
    private int _remoteAsk;                             // the latest request's number
    private string? _remoteUrl;                         // the conversation's page, from the CLI's answer
    private ChatEntry? _remoteEntry;                    // the line in the chat that says where it stands
    private readonly HashSet<string> _sent = new();     // ids of messages sent from here, until the CLI echoes them

    public List<ChatEntry> Entries { get; } = new();
    public string? SessionId { get; private set; }
    /// <summary>A turn is running; with Remote Control on, one begun from claude.ai counts too.</summary>
    public bool Busy => _turns > 0 || (_cliTurn && _remote != Remote.Off);
    /// <summary>Remote Control's state in a word or two for the status line; "" when off.</summary>
    public string RemoteStatus => _remote switch
    {
        Remote.On => "Remote Control on",
        Remote.Connecting => "Remote Control connecting…",
        Remote.Reconnecting => "Remote Control reconnecting…",
        _ => "",
    };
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

    /// <summary>The sessions with Remote Control turned on and not off again, most recent last.</summary>
    public IReadOnlyList<string> RemoteSessions => _remoteSessions;
    private readonly List<string> _remoteSessions;
    private const int RemoteSessionsKept = 100;
    /// <summary>That list changed: to be saved.</summary>
    public bool RemoteSessionsChanged;

    public ClaudeChat(Action wake, string? sessionId, IEnumerable<string> remoteSessions)
    {
        _wake = wake;
        SessionId = sessionId;
        _remoteSessions = remoteSessions.ToList();
    }

    /// <summary>The tool a permission request just arrived for, once; null if none came since the last call.</summary>
    public string? TakePermissionArrived()
    {
        var tool = _permissionArrived;
        _permissionArrived = null;
        return tool;
    }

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

    /// <summary>
    /// Send a message, starting (or resuming) the CLI first if it isn't running. <paramref name="images"/> are
    /// pasted images as data URLs; they go before the text, as image blocks.
    /// </summary>
    public void Send(string text, List<string>? images = null)
    {
        text = text.Trim();
        var blocks = new JsonArray();
        foreach (var url in images ?? new())
        {
            // "data:image/png;base64,...."
            int semi = url.IndexOf(";base64,", StringComparison.Ordinal);
            if (!url.StartsWith("data:image/", StringComparison.Ordinal) || semi < 0) continue;
            blocks.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = url[5..semi], ["data"] = url[(semi + 8)..] },
            });
        }
        if (blocks.Count > 0)
        {
            if (_process == null && !Start()) return;
            Add(ChatKind.User, text).Images = images;
            Suggest("");
            if (text.Length > 0)
            {
                if (_opening is { } op && !text.StartsWith('/')) { text = op.Format() + "\n\n" + text; _opening = null; }
                blocks.Add(new JsonObject { ["type"] = "text", ["text"] = text });
            }
            WriteMessage(blocks);
            _turns++;
            Changed = true;
            return;
        }
        if (text.Length == 0) return;
        if (text.Equals("/login", StringComparison.OrdinalIgnoreCase))
        {
            // Print mode has no /login (it is the terminal's interactive sign-in): run the CLI's own instead.
            Add(ChatKind.User, text);
            Login();
            return;
        }
        if (text.Equals("/mcp", StringComparison.OrdinalIgnoreCase))
        {
            // Print mode has no /mcp either (it is the terminal's dialog): list them here, with their buttons.
            Add(ChatKind.User, text);
            if (_process == null && !Start()) return;
            Add(ChatKind.Mcp, "").McpRows = McpRows();
            AskMcp();
            Watch(McpWatchStart);
            return;
        }
        var word = text.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        if (word[0].Equals("/rc", StringComparison.OrdinalIgnoreCase) || word[0].Equals("/remote-control", StringComparison.OrdinalIgnoreCase))
        {
            // Nor /rc: the CLI takes a request for it instead, as VS Code sends.
            Add(ChatKind.User, text);
            ToggleRemote(word.Length > 1 ? word[1] : null);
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
        WriteMessage(content);
        _turns++;
        Changed = true;
    }

    /// <summary>Hand a message to the CLI under an id, by which its echo is told from a message typed on claude.ai.</summary>
    private void WriteMessage(JsonNode content)
    {
        string id = Guid.NewGuid().ToString();
        _sent.Add(id);
        Write(new JsonObject
        {
            ["type"] = "user",
            ["uuid"] = id,
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = content },
        });
    }

    /// <summary>
    /// /rc: open this conversation on claude.ai as well (what was said so far goes along), or stop that. The
    /// request isn't in the SDK's documented set, so a CLI that refuses it only leaves the chat as it was.
    /// </summary>
    private void ToggleRemote(string? name)
    {
        bool on = _remote == Remote.Off;
        if (on && _process == null)
        {
            if (!Start()) return;
            if (_remote != Remote.Off) return;          // this chat had it on: starting has asked for it already
        }
        if (!on) RememberRemote(false);
        AskRemote(on, name);
    }

    private void AskRemote(bool on, string? name)
    {
        var request = new JsonObject { ["subtype"] = "remote_control", ["enabled"] = on };
        if (on && name != null) request["name"] = name;
        Write(new JsonObject
        {
            ["type"] = "control_request",
            ["request_id"] = RemoteRequest + ++_remoteAsk,
            ["request"] = request,
        });
        _remoteUrl = null;
        _remoteEntry = Add(ChatKind.Info, "");
        if (on) SetRemote(Remote.Connecting, "Turning on Remote Control…");
        else SetRemote(Remote.Off, "Remote Control is off.");
    }

    /// <summary>Keep in mind (or not) that the chat shown has Remote Control on. A blank one gets its id with its first turn.</summary>
    private void RememberRemote(bool on)
    {
        if (SessionId is not { } id || on == _remoteSessions.Contains(id)) return;
        if (!on) _remoteSessions.Remove(id);
        else
        {
            _remoteSessions.Add(id);
            if (_remoteSessions.Count > RemoteSessionsKept) _remoteSessions.RemoveAt(0);
        }
        RemoteSessionsChanged = true;
    }

    private void SetRemote(Remote state, string text)
    {
        _remote = state;
        if (_remoteEntry is { } e)
        {
            e.Text = text;
            e.Link = state != Remote.Off && _remoteUrl is { } url ? (url, "Open on claude.ai") : null;
            e.Dirty = true;
        }
        Changed = true;
    }

    private void RemoteOn() => SetRemote(Remote.On, "Remote Control is on: this conversation is also on claude.ai, and stored there. /rc turns it off.");

    /// <summary>The CLI's answer to /rc. The page's address comes only with it; the connection's state comes separately.</summary>
    private void RemoteAnswered(JsonElement resp)
    {
        if (Str(resp, "request_id") != RemoteRequest + _remoteAsk) return;   // toggled again since
        if (Str(resp, "subtype") == "error")
            SetRemote(Remote.Off, $"Remote Control: {Str(resp, "error") ?? "it failed."}");
        else if (_remote != Remote.Off && resp.TryGetProperty("response", out var r) && Str(r, "session_url") is { } url)
        {
            _remoteUrl = url;
            RememberRemote(true);
            RemoteOn();
        }
    }

    /// <summary>The connection to claude.ai changed. One reported as failed may still come back by itself.</summary>
    private void RemoteChanged(string? state, string? detail)
    {
        if (_remoteEntry == null) return;
        if (state == "connected" && _remoteUrl != null) RemoteOn();
        else if (state == "reconnecting" && _remote != Remote.Off) SetRemote(Remote.Reconnecting, "Remote Control lost its connection: reconnecting…");
        else if (state is "failed" or "policy_disabled" && _remote != Remote.Off)
            SetRemote(Remote.Off, $"Remote Control stopped{(detail is { Length: > 0 } ? $": {detail}" : ".")} /rc turns it on again.");
    }

    /// <summary>A message echoed by the CLI: one not sent from here was typed on claude.ai, so it is shown too.</summary>
    private void Echoed(JsonElement e, string line)
    {
        if (Str(e, "uuid") is not { } id || _sent.Remove(id) || _remote == Remote.Off) return;
        if (e.TryGetProperty("isSynthetic", out var made) && made.ValueKind == JsonValueKind.True) return;
        foreach (var (kind, text, images) in ChatTranscript.Parse(line))
            if (kind == ChatKind.User) Add(kind, text).Images = images;
        Suggest("");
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

    /// <summary>
    /// A button on the /mcp list. "login" starts the server's sign-in: the CLI hands back the page to open,
    /// either a local one it waits on (and reconnects by itself after) or claude.ai's (after which the user
    /// asks for the reconnect). "reconnect" retries the connection; "enable" and "disable" turn the server
    /// on or off (the CLI keeps that for later runs); "signout" drops its stored sign-in.
    /// </summary>
    public void Mcp(string server, string action)
    {
        if (server.Length == 0 || !McpActions.TryGetValue(action, out var a)) return;
        if (_mcpPhase.TryGetValue(server, out var now) && now != "web") return;   // one already under way
        if (_process == null && !Start()) return;
        _mcpNote.Remove(server);
        _mcpPhase[server] = a.phase;
        var request = new JsonObject { ["subtype"] = a.subtype, ["serverName"] = server };
        if (action is "enable" or "disable") request["enabled"] = action == "enable";
        Write(new JsonObject
        {
            ["type"] = "control_request",
            ["request_id"] = McpActionRequest + action + ":" + server,
            ["request"] = request,
        });
        Watch(action == "login" ? McpWatchLogin : McpWatchStart);
        UpdateMcpCards();
    }

    // Each button: the CLI's request for it, and what its row says until that is answered.
    private static readonly Dictionary<string, (string subtype, string phase)> McpActions = new()
    {
        ["login"] = ("mcp_authenticate", "starting"),
        ["reconnect"] = ("mcp_reconnect", "reconnecting"),
        ["enable"] = ("mcp_toggle", "enabling"),
        ["disable"] = ("mcp_toggle", "disabling"),
        ["signout"] = ("mcp_clear_auth", "signing out"),
    };

    private void AskMcp() => Write(new JsonObject
    {
        ["type"] = "control_request",
        ["request_id"] = McpStatusRequest,
        ["request"] = new JsonObject { ["subtype"] = "mcp_status" },
    });

    /// <summary>Ask for the servers' state every few seconds for this long (from the next Pump).</summary>
    private void Watch(double seconds) => _mcpWatchWanted = Math.Max(_mcpWatchWanted, seconds);

    /// <summary>The servers' state arrived: settle what it answers, and redraw the lists.</summary>
    private void McpStatus(JsonElement servers)
    {
        _mcp.Clear();
        bool pending = false;
        foreach (var s in servers.EnumerateArray())
        {
            if (Str(s, "name") is not { Length: > 0 } name) continue;
            string status = Str(s, "status") ?? "";
            bool unused = s.TryGetProperty("neverConnected", out var nc) && nc.ValueKind == JsonValueKind.True;
            _mcp.Add((name, status, Str(s, "error"), Str(s, "transport") ?? "", unused));
            if (status == "pending") pending = true;
            if (status == "connected" && _mcpPhase.TryGetValue(name, out var phase) && phase is "starting" or "browser" or "web")
                _mcpPhase.Remove(name);                 // the sign-in went through
        }
        if (!pending && _mcpPhase.Count == 0) _mcpWatchUntil = 0;   // settled: nothing more to watch for
        UpdateMcpCards();
    }

    /// <summary>What a button asked for answered.</summary>
    private void McpAnswered(string requestId, JsonElement resp)
    {
        var parts = requestId.Split(':', 3);
        if (parts.Length < 3) return;
        string action = parts[1], server = parts[2];
        if (!_mcpPhase.ContainsKey(server)) return;    // given up on since
        var r = resp.TryGetProperty("response", out var inner) ? inner : default;
        if (Str(resp, "subtype") == "error")
        {
            _mcpPhase.Remove(server);
            string why = Str(resp, "error") ?? "It failed.";
            _mcpNote[server] = why.Length > 160 ? why[..160] + "…" : why;
        }
        else if (action == "login" && Str(r, "authUrl") is { } url)
        {
            ChatWindow.OpenExternal(url);
            bool callback = r.TryGetProperty("callbackExpected", out var cb) && cb.ValueKind == JsonValueKind.True;
            _mcpPhase[server] = callback ? "browser" : "web";
        }
        else _mcpPhase.Remove(server);                  // done (or signed in already)
        AskMcp();
        UpdateMcpCards();
    }

    /// <summary>Rebuild every /mcp list from the latest state.</summary>
    private void UpdateMcpCards()
    {
        foreach (var e in Entries)
            if (e.Kind == ChatKind.Mcp)
            {
                e.McpRows = McpRows();
                e.Dirty = Changed = true;
            }
    }

    private List<ChatMcpRow> McpRows()
    {
        var rows = new List<ChatMcpRow>();
        foreach (var (name, status, error, transport, unused) in _mcp)
        {
            if (unused) { rows.Add(new ChatMcpRow(name, "", [], true)); continue; }
            if (_mcpPhase.TryGetValue(name, out var phase))
            {
                rows.Add(phase switch
                {
                    "starting" => new ChatMcpRow(name, "Starting sign-in…", [], false),
                    "browser" => new ChatMcpRow(name, "Finish signing in in the browser", [], false),
                    "web" => new ChatMcpRow(name, "Connect it on claude.ai, then", [("reconnect", "Reconnect")], false),
                    "enabling" => new ChatMcpRow(name, "Turning on…", [], false),
                    "disabling" => new ChatMcpRow(name, "Turning off…", [], false),
                    "signing out" => new ChatMcpRow(name, "Signing out…", [], false),
                    _ => new ChatMcpRow(name, "Reconnecting…", [], false),
                });
                continue;
            }
            string? note = _mcpNote.TryGetValue(name, out var n) ? n : null;
            // Only a server reached over the network holds a sign-in of its own to drop (claude.ai's are on the site).
            bool own = transport is "http" or "sse";
            var off = ("disable", "Turn off");
            rows.Add(status switch
            {
                "connected" => new ChatMcpRow(name, note ?? "Connected", own ? [("signout", "Sign out"), off] : [off], false),
                "needs-auth" => new ChatMcpRow(name, note ?? "Needs sign-in", [("login", "Sign in"), off], false),
                "failed" => new ChatMcpRow(name, note ?? (error != null ? $"Failed: {error}" : "Failed"), [("reconnect", "Reconnect"), off], false),
                "pending" => new ChatMcpRow(name, "Connecting…", [], false),
                "disabled" => new ChatMcpRow(name, note ?? "Off", [("enable", "Turn on")], false),
                _ => new ChatMcpRow(name, note ?? status, [], false),
            });
        }
        return rows;
    }

    /// <summary>Forget this conversation: the next message starts a new session. Done when its CLI has quit.</summary>
    public Task NewChat() => Reset(null);

    /// <summary>Switch to an earlier session from the history: its conversation is shown, the next message continues it.</summary>
    public void Open(string sessionId)
    {
        if (sessionId == SessionId && Entries.Count > 0) return;
        Reset(sessionId);
        LoadTranscript();
        if (_remoteSessions.Contains(sessionId)) Start();   // reachable from claude.ai again, without waiting for a message
    }

    /// <summary>Stop the CLI and clear what belongs to the shown conversation, then switch to <paramref name="sessionId"/>.</summary>
    private Task Reset(string? sessionId)
    {
        var stopped = Stop();
        Entries.Clear();
        _remoteEntry = null;
        _opening = null;
        ContextUsed = 0;
        Suggest("");
        UsageChanged = true;
        SessionId = sessionId;
        SessionChanged = Changed = true;
        return stopped;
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
        e.Note = o.Source;
    }

    /// <summary>Show the saved session's conversation, read back from its transcript, if not shown yet.</summary>
    public void LoadTranscript()
    {
        if (Entries.Count > 0 || SessionId == null) return;
        foreach (var (kind, text, images) in ChatTranscript.Read(Folder, SessionId))
            if (kind != ChatKind.Opening) Add(kind, text).Images = images;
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
        if (_mcpWatchWanted > 0)
        {
            _mcpWatchUntil = Math.Max(_mcpWatchUntil, t + _mcpWatchWanted);
            _mcpWatchWanted = 0;
        }
        if (_mcpWatchUntil > 0)
        {
            if (_process == null || t >= _mcpWatchUntil)
            {
                // Long enough: a sign-in not finished by now is given up, so its button comes back.
                _mcpWatchUntil = 0;
                if (_mcpPhase.Count > 0) { _mcpPhase.Clear(); UpdateMcpCards(); }
            }
            else if (t - _mcpAskedAt >= McpPollGap)
            {
                _mcpAskedAt = t;
                AskMcp();
            }
        }
        // Infinity: just started. A sign-in under way needs the CLI (it waits on the browser's answer).
        // Remote Control needs it too: with the CLI gone, claude.ai could no longer reach this conversation.
        if (Busy || Waiting || _remote != Remote.Off || _mcpPhase.Count > 0 || double.IsPositiveInfinity(_quietSince)) _quietSince = t;
        else if (_process != null && t - _quietSince > (_backgroundWork || _cliTurn ? BackgroundQuit : IdleQuit)) Stop();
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
            "--replay-user-messages",                   // echo them: how those typed on claude.ai (/rc) get here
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
            _backgroundWork = _cliTurn = false;
            _sent.Clear();
            new Thread(() => ReadOut(p, run)) { IsBackground = true, Name = "chat stdout" }.Start();
            new Thread(() => ReadErr(p)) { IsBackground = true, Name = "chat stderr" }.Start();
            Write(new JsonObject
            {
                ["type"] = "control_request",
                ["request_id"] = InitRequest,
                ["request"] = new JsonObject { ["subtype"] = "initialize" },
            });
            AskUsage();
            if (SessionId != null && _remoteSessions.Contains(SessionId)) AskRemote(true, null);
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
        if (_process == null && _mcpPhase.Count > 0)   // the CLI is gone: so is any sign-in it was waiting on
        {
            _mcpPhase.Clear();
            UpdateMcpCards();
        }
        if (_process == null && _remote != Remote.Off)  // and claude.ai's way in, until it runs again
            SetRemote(Remote.Off, "Remote Control ended with Claude Code's process. " +
                                  (SessionId != null && _remoteSessions.Contains(SessionId) ? "It comes back with the next message." : "/rc turns it on again."));
        Changed = true;
    }

    private void CancelWaiting(string? requestId = null, string answer = "Cancelled")
    {
        foreach (var e in Entries)
            if (e is { Kind: ChatKind.Permission, Answer: null } && (requestId == null || e.RequestId == requestId))
            {
                e.Answer = answer;
                e.Dirty = Changed = true;
            }
    }

    /// <summary>
    /// Quit the CLI without holding up the UI thread: closing its input ends an idle one; one still at work
    /// (or not gone within a few seconds) is killed. What it still writes belongs to an old run and is dropped.
    /// </summary>
    private Task Stop(bool wait = false)
    {
        if (_process is not { } p) return Task.CompletedTask;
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
        var done = Task.CompletedTask;
        if (wait) Finish(); else done = Task.Run(Finish);
        Settle();
        return done;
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
                    if (_remote == Remote.On) RememberRemote(true);
                }
                _cliTurn = Changed = true;              // sent as each turn begins
                _quietSince = double.PositiveInfinity;  // the idle clock starts over
                break;

            case "system" when Str(e, "subtype") == "background_tasks_changed" &&
                               e.TryGetProperty("tasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array:
                _backgroundWork = tasks.GetArrayLength() > 0;   // all that still run, each time one starts or ends
                _quietSince = double.PositiveInfinity;
                break;

            case "system" when Str(e, "subtype") == "bridge_state":
                RemoteChanged(Str(e, "state"), Str(e, "detail"));
                break;

            case "user" when e.TryGetProperty("isReplay", out var replay) && replay.ValueKind == JsonValueKind.True:
                Echoed(e, line);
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

            case "control_cancel_request":                // the CLI withdrew a question (an interrupt, say, or answered on claude.ai)
                if (Str(e, "request_id") is { } cancelled)
                    CancelWaiting(cancelled, _remote != Remote.Off ? "Answered on claude.ai, or cancelled" : "Cancelled");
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
                    if (!Commands.Exists(c => c.name == "mcp"))    // the same
                        Commands.Add(("mcp", "Show the MCP servers, and sign in to those that need it", ""));
                    if (!Commands.Exists(c => c.name is "rc" or "remote-control"))   // and again
                        Commands.Add(("rc", "Remote Control: go on with this chat from claude.ai or your phone, or stop that", "[name]"));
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

            case "control_response" when e.TryGetProperty("response", out var resp) && Str(resp, "request_id") == McpStatusRequest:
                if (resp.TryGetProperty("response", out var status) && status.ValueKind == JsonValueKind.Object &&
                    status.TryGetProperty("mcpServers", out var servers) && servers.ValueKind == JsonValueKind.Array)
                    McpStatus(servers);
                break;

            case "control_response" when e.TryGetProperty("response", out var resp) &&
                                         Str(resp, "request_id") is { } remoteId && remoteId.StartsWith(RemoteRequest, StringComparison.Ordinal):
                RemoteAnswered(resp);
                break;

            case "control_response" when e.TryGetProperty("response", out var resp) &&
                                         Str(resp, "request_id") is { } mcpId && mcpId.StartsWith(McpActionRequest, StringComparison.Ordinal):
                McpAnswered(mcpId, resp);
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
                _cliTurn = false;
                _quietSince = double.PositiveInfinity;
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
