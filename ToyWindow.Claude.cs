using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SharpGen.Runtime;
using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// What Claude Code is doing where the user can't see it, shown in the speech bubble. Background agents
/// (subagents) never show their steps in the chat, so theirs always come through. Their start and end,
/// which the chat does show, come through like the main session's steps: only while the window the
/// session runs in is hidden or mostly covered. Fed by hooks through <see cref="ClaudeFeed"/>.
/// </summary>
internal sealed partial class ToyWindow
{
    private const double ClaudeMinShow = 1;             // seconds a line stays before the next replaces it
    private const double ClaudeStale = 15;              // a line not shown by then is dropped
    private const double ClaudeHold = 4;                // seconds a line stays once fully shown
    private const double LongTurn = 10;                // a main turn this long gets a "done" when it ends
    private const double SeenReuse = 1;                 // seconds an "is it on screen" answer is reused
    private const float SeenShare = 0.5f;               // a window this much uncovered counts as seen
    private const double RelayQuiet = 60;               // seconds after the last line before idle tricks resume
    private const double ChimeGap = 10;                 // seconds: one chime for a burst of things waiting
    private double _lastChime = double.NegativeInfinity;

    /// <summary>Apps Claude Code runs in: while one of their windows is in view, the main session's steps are on screen.</summary>
    private static readonly HashSet<string> ClaudeHosts = new(StringComparer.OrdinalIgnoreCase)
        { "Code", "Code - Insiders", "Cursor", "Windsurf", "WindowsTerminal", "Claude" };

    /// <summary>Tools that are bookkeeping, not work worth a line.</summary>
    private static readonly HashSet<string> QuietTools = new()
        { "ToolSearch", "SubagentHandback", "SendMessage", "ListAgents", "TodoWrite", "TaskStop", "ScheduleWakeup" };

    private ClaudeFeed? _claude;
    // stickyFor: the project it waits on; chat: the chat's session, for a line about the chat window's work.
    // jump: the session's app, to switch to from the bubble.
    private (string text, string caption, double at, string? stickyFor, string? chat, ClaudeTarget? jump)? _claudeNext;
    private bool _claudeBubble;                         // the bubble showing is a Claude line
    private double _claudeShownAt = double.NegativeInfinity;
    private double _lastClaudeLine = double.NegativeInfinity;
    private (string desc, string type)? _agentLaunch;   // the last Agent call, named before its SubagentStart
    private readonly Dictionary<string, string> _agentNames = new();
    private readonly Dictionary<string, double> _turnStart = new();
    private readonly HashSet<string> _awaitingAgents = new();   // sessions whose turn ended with background agents running
    private readonly HashSet<string> _turnsKnown = new();       // sessions with a turn's start or end heard by this copy
    // Projects of sessions heard from lately, and when: a window naming one of them belongs to that session.
    private readonly Dictionary<string, double> _projects = new(StringComparer.OrdinalIgnoreCase);
    private const double ProjectForget = 12 * 3600;     // seconds of silence before a project is forgotten
    private (string project, double at, bool seen) _seenCache = ("", double.NegativeInfinity, false);

    private void InitClaude()
    {
        _claude = new ClaudeFeed(() => PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero));
        // The exe was moved since the hooks were added: point them here. Left alone while the old one
        // still exists, so a second copy (a test build) doesn't take them over.
        if (ClaudeHooks.InstalledPath() is not { } path) return;
        if (!File.Exists(path) && Environment.ProcessPath is { } me) ClaudeHooks.Install(me);
        // Installed by an earlier version that listened to fewer events: add the rest, same exe.
        else if (ClaudeHooks.Incomplete()) ClaudeHooks.Install(path);
    }

    /// <summary>"Show Claude activity": add or remove the hooks in Claude Code's settings, and say what happened.</summary>
    private void ToggleClaudeHooks(double t)
    {
        bool on = ClaudeHooks.InstalledPath() == null;
        bool ok = on ? Environment.ProcessPath is { } me && ClaudeHooks.Install(me) : ClaudeHooks.Uninstall();
        if (!on) StopClaudeLines(t);
        ShowQuote(new Quote(
            !ok ? "Couldn't change Claude Code's settings file (~/.claude/settings.json)."
            : on ? "I'll show what Claude is doing while you can't see it."
            : "Claude activity off.", "Claude"), t);
    }

    /// <summary>Every frame: take new events, and show the latest line when the bubble is free for it.</summary>
    private void ClaudeTick(double t)
    {
        if (_claude == null) return;
        while (_claude.TryTake(out var json))
        {
            try { OnClaudeEvent(json, t); }
            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { }
        }

        _scene.Relaying = t - _lastClaudeLine < RelayQuiet;
        _scene.Stirring = BackgroundBusy(t) || MainTurnBusy(t);
        _scene.HasNews = false;
        if (_claudeNext is not { } next) return;
        // A sticky one (a turn is over) waits however long it takes; a step soon means nothing.
        if (next.stickyFor == null && t - next.at > ClaudeStale) { _claudeNext = null; return; }
        _scene.PullTogether();                          // in pieces: something to say brings it back
        if (Reading || _bubble != null && !_claudeBubble) return;  // a quote or notice keeps its turn
        if (_bubbleSticky && next.stickyFor == null) { _claudeNext = null; return; }   // a step doesn't push out "your turn"
        if (_claudeBubble && (t - _claudeShownAt < ClaudeMinShow || BubbleHovered())) return; // being read: the next waits
        if (!UserReachable()) return;
        if (!ShapeFree())
        {
            // The chime for it has gone already: cut the trip short rather than leave the bubble seconds behind.
            _scene.HasNews = next.stickyFor != null;
            return;
        }
        _claudeNext = null;
        ShowClaudeLine(next.text, next.caption, t, next.stickyFor, next.chat, next.jump);
    }

    /// <summary>Switched off from the menu: drop what's waiting and let a Claude line on screen fade.</summary>
    private void StopClaudeLines(double t)
    {
        _claudeNext = null;
        _lastClaudeLine = double.NegativeInfinity;
        _agentNames.Clear();
        _turnStart.Clear();
        _awaitingAgents.Clear();
        _turnsKnown.Clear();
        _mainTurns.Clear();
        if (_claudeBubble) DismissBubble(t);
    }

    /// <summary>The shape is whole and at rest: no trick or trip under way, so the bubble holds still to be clicked.</summary>
    private bool ShapeFree() => _scene.AtRest && !_scene.Dragging && !_pressed && !_scene.Dozing;

    /// <summary>The user is here and not in Do Not Disturb.</summary>
    private bool UserReachable() =>
        _lastInputTick != 0 && UserInput.SecondsSince(_lastInputTick) < 120 &&
        SHQueryUserNotificationState(out int state) == 0 && state == QUNS_ACCEPTS_NOTIFICATIONS;

    private void OnClaudeEvent(string json, double t)
    {
        using var doc = JsonDocument.Parse(json);
        var e = doc.RootElement;
        string ev = Str(e, "hook_event_name") ?? "";
        string session = Str(e, "session_id") ?? "";
        if (IsScheduledSession(session)) return;
        // The chat window's own session: "on screen" means that window is in view (see ClaudeOnScreen).
        _eventFromChat = IsChatFolder(Str(e, "cwd"));
        _eventSession = session;
        // The session's project folder (see ClaudeFeed.WithProjectDir), else where it is working now.
        string project = (Str(e, "project_dir") ?? Str(e, "cwd")) is { } dir ? Path.GetFileName(dir.TrimEnd('\\', '/')) : "Claude";
        _projects[project] = t;
        foreach (var (p, heard) in _projects)
            if (t - heard > ProjectForget) { _projects.Remove(p); break; }   // one an event is plenty
        string? agent = Str(e, "agent_id");
        TrackBackground(e, ev, session, agent, t);
        TrackMainTurn(e, ev, session, agent, t);

        switch (ev)
        {
            // Background work finishing wakes the session with a notification, which comes as a prompt too:
            // the turn it continues is not a new one, so its Stop still counts as the end of the wait.
            case "UserPromptSubmit" when Str(e, "prompt")?.StartsWith("<task-notification>", StringComparison.Ordinal) == true:
                _turnsKnown.Add(session);
                break;

            case "UserPromptSubmit":
                _turnsKnown.Add(session);
                _turnStart[session] = t;
                _awaitingAgents.Remove(session);        // a new turn: its own Stop says what is still running
                break;

            case "SubagentStart" when agent != null:
            {
                string type = Str(e, "agent_type") ?? "agent";
                string name = _agentLaunch is { } l && l.type == type ? l.desc : type;
                _agentLaunch = null;
                _agentNames[agent] = name;
                // The launch shows in the chat too: only worth a line when that is out of view.
                if (!ClaudeOnScreen(project, t)) Queue($"Started: {name}", $"{type} · {project}", t, jump: Target(e, session, project));
                break;
            }

            // Only agents seen starting: Claude Code's own helpers (no SubagentStart, an empty agent_type)
            // stop right after the main turn's Stop, and would push a bare "Done:" over "your turn".
            case "SubagentStop" when agent != null:
            {
                if (!_agentNames.Remove(agent, out var name)) break;
                if (!ClaudeOnScreen(project, t)) Queue($"Done: {name}", $"{Str(e, "agent_type") ?? "agent"} · {project}", t, jump: Target(e, session, project));
                break;
            }

            case "PreToolUse":
            {
                string tool = Str(e, "tool_name") ?? "";
                var input = e.TryGetProperty("tool_input", out var ti) && ti.ValueKind == JsonValueKind.Object ? ti : default;
                if (tool == "Agent" && input.ValueKind == JsonValueKind.Object)
                    _agentLaunch = (Str(input, "description") ?? "agent", Str(input, "subagent_type") ?? "general-purpose");
                if (StepLine(tool, input) is not { } line) break;
                if (agent != null)
                {
                    if (_eventFromChat && ChatSeen(t)) break;    // the chat window shows its agents' steps too
                    string name = _agentNames.TryGetValue(agent, out var n) ? n : Str(e, "agent_type") ?? "agent";
                    Queue(line, $"{name} · {project}", t, jump: Target(e, session, project));
                }
                else if (!ClaudeOnScreen(project, t)) Queue(line, project, t, jump: Target(e, session, project));
                break;
            }

            case "Notification" when agent == null:
                if (!ClaudeOnScreen(project, t) && Str(e, "message") is { } msg)
                {
                    // A permission or a question holds the session up: it waits, like "your turn".
                    bool waits = WaitsOnUser(Str(e, "notification_type"), msg);
                    Queue(msg, project, t, stickyFor: waits ? StickyKey(project) : null, jump: Target(e, session, project));
                    if (waits) ChimeFor(t);
                }
                break;

            case "StopFailure" when agent == null:   // the turn ended on an API error (a usage limit, say): no Stop comes
                _turnStart.Remove(session);
                _awaitingAgents.Remove(session);
                _turnsKnown.Add(session);
                break;

            case "Stop" when agent == null:
            {
                int running = InFlight(e);
                bool announce;
                if (_turnStart.Remove(session, out double start)) announce = t - start >= LongTurn;
                // Woken by its background agents finishing, not by a prompt: the turn they kept open is over
                // once none is left. However short this last stretch, the whole wait wasn't.
                else if (_awaitingAgents.Contains(session)) announce = running == 0;
                // Began before this copy was running (restarted mid-turn, say): how long it took is unknown,
                // so it is announced, short or not. Only then: a session whose turns this copy has followed
                // and still gets here is in a short stretch of its own (a wake after background work that
                // ended with the turn, a Stop hook sending it on), already announced or not worth it.
                else announce = !_turnsKnown.Contains(session);
                _turnsKnown.Add(session);
                if (running > 0) _awaitingAgents.Add(session);
                else _awaitingAgents.Remove(session);
                if (announce && !ClaudeOnScreen(project, t))
                {
                    Queue(running > 0 ? $"Finished; {running} background agent{(running > 1 ? "s" : "")} still at work." : "Finished. Your turn.",
                          project, t, stickyFor: running == 0 ? StickyKey(project) : null, jump: Target(e, session, project));
                    // With work still running it isn't the user's turn yet: a passing line, no chime; the last Stop
                    // brings the sticky "your turn" with its chime.
                    if (running == 0) ChimeFor(t);
                }
                break;
            }
        }
    }

    // Background work per session, for the swirl (ToyScene.Stirring): agents by id, from their start and
    // stop; background commands, counted up as each starts and reset to what every Stop reports still
    // running (a finished one wakes the session, so a Stop follows). A session quiet for long is forgotten,
    // in case it was closed with work still listed.
    private sealed class Background { public readonly HashSet<string> Agents = new(); public int Tasks; public double Heard; }
    private readonly Dictionary<string, Background> _background = new();
    private const double BackgroundForget = 3600;

    private void TrackBackground(JsonElement e, string ev, string session, string? agent, double t)
    {
        if (!_background.TryGetValue(session, out var b))
        {
            if (ev is not ("SubagentStart" or "PreToolUse")) return;
            _background[session] = b = new Background();
        }
        b.Heard = t;
        switch (ev)
        {
            case "SubagentStart" when agent != null:
                b.Agents.Add(agent);
                break;
            case "SubagentStop" when agent != null:
                b.Agents.Remove(agent);
                break;
            case "PreToolUse" when e.TryGetProperty("tool_input", out var input) && input.ValueKind == JsonValueKind.Object &&
                                   input.TryGetProperty("run_in_background", out var bg) && bg.ValueKind == JsonValueKind.True:
                b.Tasks++;
                break;
            case "Stop" when agent == null:
                b.Tasks = InFlight(e);
                break;
        }
        if (b.Tasks == 0 && b.Agents.Count == 0) _background.Remove(session);
    }

    // Main turns in progress, for the swirl: from the prompt to its Stop. An interrupted turn sends no Stop
    // but leaves a line in its transcript, so what is appended there is checked for it. One that ends without
    // either (its window closed) is forgotten once quiet for long; a single long foreground command can
    // outlast that and end the swirl early, which is the lesser fault.
    private sealed class MainTurn
    {
        public string? Transcript;
        public long Read;                               // how far into the transcript has been looked at
        public bool Waiting;                            // held up until the user answers: not at work
        public double Heard;
    }
    private readonly Dictionary<string, MainTurn> _mainTurns = new();
    private const double MainTurnForget = 600;
    private const double TranscriptCheck = 1;           // seconds between looks at the transcripts
    private double _transcriptsAt = double.NegativeInfinity;

    private void TrackMainTurn(JsonElement e, string ev, string session, string? agent, double t)
    {
        if (ev == "UserPromptSubmit")
        {
            string? path = Str(e, "transcript_path");
            _mainTurns[session] = new MainTurn { Transcript = path, Read = FileLength(path), Heard = t };
            return;
        }
        if (!_mainTurns.TryGetValue(session, out var turn)) return;
        turn.Heard = t;
        if (agent != null) return;                      // an agent's step: the turn itself hasn't moved
        switch (ev)
        {
            case "Stop" or "StopFailure":
                _mainTurns.Remove(session);
                break;
            case "PreToolUse":
                turn.Waiting = false;
                if (Str(e, "tool_name") is "AskUserQuestion" or "ExitPlanMode") Wait();
                break;
            // Not a background session's question: that one doesn't hold this turn up.
            case "Notification" when Str(e, "notification_type") is var type && type != "agent_needs_input" &&
                                     WaitsOnUser(type, Str(e, "message") ?? ""):
                Wait();
                break;
        }

        void Wait()
        {
            turn.Read = Math.Max(turn.Read, FileLength(turn.Transcript));   // only results from here on are the answer
            turn.Waiting = true;
        }
    }

    /// <summary>A main turn is at work, in view or not; one waiting for the user's answer isn't.</summary>
    private bool MainTurnBusy(double t)
    {
        if (_mainTurns.Count == 0) return false;
        if (t - _transcriptsAt >= TranscriptCheck)
        {
            _transcriptsAt = t;
            foreach (var (session, turn) in _mainTurns)
                if (ReadTranscript(turn, t) || t - turn.Heard > (turn.Waiting ? BackgroundForget : MainTurnForget))
                    _mainTurns.Remove(session);
        }
        foreach (var turn in _mainTurns.Values)
            if (!turn.Waiting) return true;
        return false;
    }

    /// <summary>
    /// Look at the whole lines added to a turn's transcript since last time. True if the user interrupted it.
    /// A tool's result ends a wait: no hook tells of the answer itself, so an approved command counts as
    /// waiting until it is done.
    /// </summary>
    private static bool ReadTranscript(MainTurn turn, double t)
    {
        if (turn.Transcript == null || FileLength(turn.Transcript) <= turn.Read) return false;
        try
        {
            using var f = new FileStream(turn.Transcript, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            f.Position = turn.Read;
            var bytes = new byte[f.Length - turn.Read];
            var added = bytes.AsSpan(0, f.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false));
            added = added[..(added.LastIndexOf((byte)'\n') + 1)];     // a line still being written: next time
            if (added.IsEmpty) return false;
            turn.Read += added.Length;
            turn.Heard = t;
            // Quoted inside another text (a tool's output, say) the quotes are escaped, so these don't match there.
            if (added.IndexOf("\"text\":\"[Request interrupted by user"u8) >= 0) return true;
            if (added.IndexOf("\"type\":\"tool_result\""u8) >= 0) turn.Waiting = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return false;
    }

    private static long FileLength(string? path) => path != null && new FileInfo(path) is { Exists: true } f ? f.Length : 0;

    /// <summary>The background work a Stop lists as not finished yet: running, or pending its start.</summary>
    private static int InFlight(JsonElement e)
    {
        int n = 0;
        if (e.TryGetProperty("background_tasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
            foreach (var task in tasks.EnumerateArray())
                if (Str(task, "status") is "running" or "pending") n++;
        return n;
    }

    /// <summary>Some session has background work running.</summary>
    private bool BackgroundBusy(double t)
    {
        foreach (var (session, b) in _background)
            if (t - b.Heard > BackgroundForget) { _background.Remove(session); break; }   // one a frame is plenty
        return _background.Count > 0;
    }

    /// <summary>
    /// A notification that holds the session up until the user answers (a permission, an MCP server's form
    /// or URL, a background session's question, a usage limit reset waiting for Enter), not a reminder that
    /// it sits idle (that follows a turn already announced) or a sign-in done. By its type, or by its
    /// wording where the type is missing (older Claude Code).
    /// </summary>
    private static bool WaitsOnUser(string? type, string message) =>
        type is not null ? type is "permission_prompt" or "elicitation_dialog" or "elicitation_url_dialog"
                                   or "agent_needs_input" or "quota_auto_resume_stale"
                         : message.Contains("permission", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The chime for something waiting on the user, when they asked for it: as it happens (they may not be
    /// looking, which is the point), but not in Do Not Disturb, a presentation or a full-screen game, nor
    /// with the screen locked, and once for a burst (several sessions finishing together).
    /// </summary>
    private void ChimeFor(double t)
    {
        if (!_settings.Sounds || t - _lastChime < ChimeGap) return;
        if (SHQueryUserNotificationState(out int state) != 0 || state != QUNS_ACCEPTS_NOTIFICATIONS) return;
        _lastChime = t;
        Chime.Play();
    }

    private void Queue(string text, string caption, double t, string? stickyFor = null, ClaudeTarget? jump = null)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        if (text.Length > 90) text = text[..89].TrimEnd() + "…";
        if (stickyFor == null && _claudeNext is { stickyFor: not null }) return;    // "your turn" waiting: keep it
        _claudeNext = (text, caption, t, stickyFor, _eventFromChat && _eventSession.Length > 0 ? _eventSession : null, jump);
        _lastClaudeLine = t;
    }

    /// <summary>A short line for a tool call, or null for bookkeeping not worth showing.</summary>
    internal static string? StepLine(string tool, JsonElement input)
    {
        if (QuietTools.Contains(tool)) return null;
        string? Arg(string name) => input.ValueKind == JsonValueKind.Object ? Str(input, name) : null;
        string? File() => Arg("file_path") is { } p ? Path.GetFileName(p) : null;
        switch (tool)
        {
            case "Bash" or "PowerShell":
                return Arg("description") ?? Arg("command")?.Split('\n')[0];
            case "Read": return $"Reading {File()}";
            case "Edit" or "NotebookEdit": return $"Editing {File()}";
            case "Write": return $"Writing {File()}";
            case "Grep": return $"Searching for “{Arg("pattern")}”";
            case "Glob": return $"Looking for {Arg("pattern")}";
            case "WebSearch": return $"Searching the web: {Arg("query")}";
            case "WebFetch":
                return Uri.TryCreate(Arg("url"), UriKind.Absolute, out var u) ? $"Reading {u.Host}" : "Reading a web page";
            case "Agent": return $"Sending off {Arg("subagent_type") ?? "an agent"}: {Arg("description")}";
            case "Skill": return $"Using {Arg("skill")}";
        }
        if (tool.StartsWith("mcp__", StringComparison.Ordinal))
        {
            var parts = tool.Split("__", 3);
            return parts.Length == 3 ? $"{parts[1]}: {parts[2]}" : tool;
        }
        return tool;
    }

    // The app each session was started from, by session id: it doesn't change, so each transcript is read once.
    private readonly Dictionary<string, string?> _entrypoints = new();

    /// <summary>
    /// Where the session a line is about runs, to switch to from the bubble. Not for the chat window's own
    /// sessions: their bubble opens the chat instead. The app is the "entrypoint" its transcript's lines name
    /// (claude-vscode, claude-desktop, cli, ...), from the first lines that have it.
    /// </summary>
    private ClaudeTarget? Target(JsonElement e, string session, string project)
    {
        if (_eventFromChat) return null;
        if (!_entrypoints.TryGetValue(session, out var entry) && Str(e, "transcript_path") is { } path)
        {
            try
            {
                using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                string? line;
                for (int n = 0; n < 50 && entry == null && (line = reader.ReadLine()) != null; n++)
                    if (line.Contains("\"entrypoint\""))
                        try
                        {
                            using var doc = JsonDocument.Parse(line);
                            entry = Str(doc.RootElement, "entrypoint");
                        }
                        catch (JsonException) { }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            if (entry != null) _entrypoints[session] = entry;  // not found yet: maybe written later, so asked again
        }
        return new ClaudeTarget(project, entry);
    }

    /// <summary>
    /// Bring the session's window to the front: for VS Code (and its kin) the one whose title names the
    /// project, for the Claude app its window, else a window of any app Claude Code runs in that names it.
    /// When no window names it (a multi-root workspace's title names the workspace), the topmost one that
    /// names no other session's project, as <see cref="ClaudeOnScreen"/> assumes.
    /// Restored first if minimized. False if none was found; then nothing happens.
    /// </summary>
    private bool JumpTo(ClaudeTarget target)
    {
        string[]? apps = target.Entrypoint switch
        {
            "claude-vscode" => ["Code", "Code - Insiders", "Cursor", "Windsurf"],
            "claude-desktop" => ["Claude"],
            _ => null,
        };
        bool byTitle = target.Entrypoint != "claude-desktop";
        IntPtr found = IntPtr.Zero, unclaimed = IntPtr.Zero;
        var names = new Dictionary<uint, string?>();
        EnumWindows((h, _) =>
        {
            if (h == _hwnd || !IsWindowVisible(h) || GetWindowThreadProcessId(h, out uint pid) == 0) return true;
            if (!names.TryGetValue(pid, out var name)) names[pid] = name = ProcessName(pid);
            if (name == null || !(apps?.Contains(name, StringComparer.OrdinalIgnoreCase) ?? ClaudeHosts.Contains(name))) return true;
            string title = WindowTitle(h);
            if (title.Length == 0) return true;
            if (byTitle && !NamesProject(title, target.Project))
            {
                // A workspace window names the workspace, not the folder: kept in case no window names the project.
                if (unclaimed == IntPtr.Zero && !ClaimedByOther(title, target.Project)) unclaimed = h;
                return true;
            }
            found = h;                                  // top of the z-order first: the one used last
            return false;
        }, IntPtr.Zero);
        if (found == IntPtr.Zero) found = unclaimed;
        if (found == IntPtr.Zero) return false;

        if (IsIconic(found)) ShowWindow(found, SW_RESTORE);
        if (!SetForegroundWindow(found))
        {
            // Refused (another app took the focus since the click): borrow the front window's input to be let through.
            uint front = GetWindowThreadProcessId(GetForegroundWindow(), out _), me = GetCurrentThreadId();
            bool attached = front != 0 && front != me && AttachThreadInput(me, front, true);
            SetForegroundWindow(found);
            BringWindowToTop(found);
            if (attached) AttachThreadInput(me, front, false);
        }
        return true;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// The window in front is the session's: one of an app Claude Code runs in whose title names the
    /// project (VS Code names the folder in its title), or, when no such window is open, one that names
    /// no other session's project (a terminal, the Claude app, a VS Code workspace named otherwise).
    /// </summary>
    private bool ClaudeInFront(string project)
    {
        if (project == ChatSticky) return _chatWindow is { IsOpen: true } w && GetForegroundWindow() == w.Handle;
        if (project == ScheduledSticky) return false;   // no window of its own: up until read or clicked
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero || GetWindowThreadProcessId(h, out uint pid) == 0) return false;
        if (ProcessName(pid) is not { } name || !ClaudeHosts.Contains(name)) return false;
        string title = WindowTitle(h);
        if (NamesProject(title, project)) return true;
        if (ClaimedByOther(title, project)) return false;
        // Unclaimed: the session's only if no window names its project.
        foreach (var (hwnd, _) in WindowObstacles.CollectWithHandles(_hwnd))
            if (GetWindowThreadProcessId(hwnd, out uint p) != 0 && ProcessName(p) is { } n && ClaudeHosts.Contains(n) &&
                NamesProject(WindowTitle(hwnd), project)) return false;
        return true;
    }

    private static string WindowTitle(IntPtr h)
    {
        var title = new StringBuilder(512);
        GetWindowText(h, title, title.Capacity);
        return title.ToString();
    }

    /// <summary>The title names the project of another session heard from lately: that window is that session's.</summary>
    private bool ClaimedByOther(string title, string project) =>
        _projects.Keys.Any(p => !p.Equals(project, StringComparison.OrdinalIgnoreCase) && NamesProject(title, p));

    /// <summary>
    /// Whether the session's conversation is likely in view: a window of an app Claude Code runs in, whose
    /// title names the project (or any such window, when none does), is at least half uncovered.
    /// Reused for a second, since events come in bursts.
    /// </summary>
    private bool ClaudeOnScreen(string project, double t)
    {
        if (_eventFromChat) return ChatSeen(t);
        if (_seenCache.project == project && t - _seenCache.at < SeenReuse) return _seenCache.seen;
        bool seen = FindClaudeOnScreen(project);
        _seenCache = (project, t, seen);
        return seen;
    }

    private bool FindClaudeOnScreen(string project)
    {
        var windows = WindowObstacles.CollectWithHandles(_hwnd);   // top of the z-order first
        var names = new Dictionary<uint, string?>();
        var hosts = new List<(int index, bool named, bool claimed)>();
        for (int i = 0; i < windows.Count; i++)
        {
            if (GetWindowThreadProcessId(windows[i].Hwnd, out uint pid) == 0) continue;
            if (!names.TryGetValue(pid, out var name)) names[pid] = name = ProcessName(pid);
            if (name == null || !ClaudeHosts.Contains(name)) continue;
            string title = WindowTitle(windows[i].Hwnd);
            hosts.Add((i, NamesProject(title, project), ClaimedByOther(title, project)));
        }
        // No window names the project: any not claimed by another session may be showing it.
        bool anyNamed = hosts.Exists(h => h.named);
        foreach (var (i, named, claimed) in hosts)
            if ((named || !anyNamed && !claimed) && UncoveredShare(windows, i) >= SeenShare) return true;
        return false;
    }

    /// <summary>
    /// Whether a window title names the project as one of its " - " parts, as VS Code's do
    /// ("file - folder - Visual Studio Code"): a whole part, so "Desk" doesn't match "DeskShardling".
    /// </summary>
    private static bool NamesProject(string title, string project) =>
        title.Split(" - ").Any(part => part.Trim().TrimStart('●', ' ').Equals(project, StringComparison.OrdinalIgnoreCase));

    private static string? ProcessName(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
    }

    /// <summary>Share of window <paramref name="i"/> not covered by the windows above it, on a grid of sample points.</summary>
    private static float UncoveredShare(List<(IntPtr Hwnd, Int32Rect Rect)> windows, int i)
    {
        const int n = 12;
        var r = windows[i].Rect;
        int open = 0;
        for (int gy = 0; gy < n; gy++)
            for (int gx = 0; gx < n; gx++)
            {
                int x = r.X + (2 * gx + 1) * r.Width / (2 * n), y = r.Y + (2 * gy + 1) * r.Height / (2 * n);
                bool covered = false;
                for (int j = 0; j < i && !covered; j++)
                {
                    var o = windows[j].Rect;
                    covered = x >= o.X && x < o.X + o.Width && y >= o.Y && y < o.Y + o.Height;
                }
                if (!covered) open++;
            }
        return open / (float)(n * n);
    }

    /// <summary>
    /// Show a line: popping out as a fresh bubble, or, while a Claude line is still up (fading included),
    /// swapped in place without the pop so a run of steps reads as one bubble updating.
    /// </summary>
    private void ShowClaudeLine(string text, string caption, double t, string? stickyFor = null, string? chat = null,
                                ClaudeTarget? jump = null)
    {
        if (_gfx == null) return;
        // Still up, even fading out (it comes back): reuse it, unless it was clicked away.
        bool inPlace = _claudeBubble && _bubble != null && !_bubbleClosing;
        var q = new Quote(text, caption, ChatSession: chat, Jump: jump);
        if (!inPlace)
        {
            ShowQuote(q, t, quiet: true);
            if (_bubble != q) return;
        }
        else
        {
            try { _bubbleSize = _gfx.StartBubble(q, _scene.WaterColor, keepShown: true); }
            catch (SharpGenException) { return; }
            _bubble = q;
            _bubbleClosing = false;
            _bubbleLen = text.Length;
            _bubbleStart = t - PopTime;                 // already out: no pop
            _revealStart = t;
            _revealEnd = t + Math.Min(_bubbleLen / RevealRate, MaxReveal);
            _bubblePlaced = (new(float.NaN), -1, -1);
        }
        _bubbleEnd = _revealEnd + ClaudeHold;
        _bubbleSticky = false;
        if (stickyFor != null)
        {
            // Up until the user is back: switches to the session's window, rests the cursor on it, or clicks it.
            _bubbleEnd = double.PositiveInfinity;
            _bubbleSticky = true;
            _stickyProject = stickyFor;
        }
        _claudeBubble = true;
        _claudeShownAt = t;
    }
}
