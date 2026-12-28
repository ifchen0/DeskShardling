using System.Collections.Concurrent;
using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// Chat with Claude (<see cref="ClaudeChat"/>, <see cref="ChatWindow"/>): with the option on, a double-click
/// opens the chat window instead of shattering the cube. Offered only with Claude Code's CLI installed.
/// The window comes and goes as the user opens and closes it; the CLI quits on its own when idle.
/// </summary>
internal sealed partial class ToyWindow
{
    private const int MenuChatToggle = 16, MenuChatOpen = 17;
    private const double ChatFlushGap = 0.08;           // seconds between redraws while text streams in

    private ClaudeChat? _chat;
    private ChatWindow? _chatWindow;
    private double _chatFlushedAt = double.NegativeInfinity;
    private bool _chatBusyShown, _chatCleared;
    private bool _chatClearKeepsList;                   // the pending clear comes from deleting the chat in use: the list stays up
    private string _chatStatusShown = "";
    private Rgb? _chatTintShown;
    private (double at, bool seen) _chatSeenCache = (double.NegativeInfinity, false);
    private LoopContext? _loopContext;

    private bool ChatEnabled => _settings.ClaudeChat && ClaudePicks.CliAvailable;

    /// <summary>
    /// The context the chat window's set-up runs in: its async continuations come back to this thread's
    /// loop, not a pool thread, as the WebView2 objects may only be touched here. Installed only around that
    /// set-up (and while the loop runs what came back), so other async work keeps its own threads.
    /// </summary>
    private void InitLoopContext() =>
        _loopContext = new LoopContext(() => PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero));

    /// <summary>
    /// Opening the window picks up the last chat; a new topic from a bubble (<paramref name="newTopic"/>) starts
    /// a blank one instead (earlier ones are in the history), never while Claude is still at work on the last one.
    /// With a <paramref name="session"/> it shows that chat instead (the caller has checked it may switch).
    /// </summary>
    private void OpenChat(bool newTopic = false, string? session = null)
    {
        _chat ??= new ClaudeChat(() => PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero), _settings.ChatSession, _settings.ChatRemote);
        if (session != null)
        {
            ScheduleOpened(session);
            if (_chat.SessionId != session)
            {
                _chat.Open(session);
                _chatCleared = true; _chatClearKeepsList = false;   // opened from outside: show it, not the list
            }
            else _chat.LoadTranscript();                // shown already, or read back after a restart
        }
        else if (newTopic && !_chat.Busy && !_chat.Waiting && (_chat.SessionId != null || _chat.Entries.Count > 0))
        {
            _chat.NewChat();
            _chatCleared = true; _chatClearKeepsList = false;
        }
        else _chat.LoadTranscript();
        if (_chatWindow is { IsOpen: true } open) { open.Activate(); return; }
        var at = ToPx(_scene.P.X, _scene.P.Y);
        var w = _loopContext!.Run(() => new ChatWindow((int)at.X, (int)at.Y));
        w.SendRequested += (text, images) => _chat?.Send(text, images);
        w.StopRequested += () => _chat?.Interrupt();
        w.NewChatRequested += () => { _chat?.NewChat(); _chatCleared = true; };
        w.PermissionAnswered += (id, allow) => _chat?.Answer(id, allow);
        w.McpRequested += (server, action) => _chat?.Mcp(server, action);
        // The list is read off the UI thread (the Recycle Bin part reads every deleted transcript's record),
        // so the toy doesn't stall; after a delete or a restore it is sent again, both parts up to date.
        w.HistoryRequested += () => Load(null, refresh: false);
        void Refresh(Action change) => Load(change, refresh: true);
        void Load(Action? change, bool refresh) => Task.Run(() =>
        {
            change?.Invoke();
            var items = ChatTranscript.List(ClaudeChat.Folder);
            var deleted = ChatTranscript.Deleted(ClaudeChat.Folder);
            _loopContext!.Post(_ => { if (w.IsOpen) w.ShowHistory(items, _chat?.SessionId, deleted, refresh); }, null);
        });
        w.DeleteRequested += id =>
        {
            if (id.Length == 0) return;
            // The chat in use: start a new one, and move the file once its CLI has quit and stopped writing to it.
            var stopped = Task.CompletedTask;
            if (_chat != null && id == _chat.SessionId) { stopped = _chat.NewChat(); _chatCleared = _chatClearKeepsList = true; }
            Refresh(() => { stopped.Wait(); ChatTranscript.Delete(ClaudeChat.Folder, id); });
        };
        w.RestoreRequested += id => { if (id.Length > 0) Refresh(() => ChatTranscript.Restore(ClaudeChat.Folder, id)); };
        w.OpenRequested += id =>
        {
            if (_chat == null || id.Length == 0) return;
            ScheduleOpened(id);
            if (id == _chat.SessionId) return;
            _chat.Open(id);
            _chatCleared = true;
        };
        w.Ready += () =>
        {
            if (_chat == null) return;
            _chat.CommandsChanged = _chat.Commands.Count > 0;
            _chat.UsageChanged = true;
            _chat.SuggestionChanged = true;
            foreach (var e in _chat.Entries) e.Dirty = true;
            _chat.Changed = true;
            _chatBusyShown = !_chat.Busy;               // send the state afresh
            _chatTintShown = null;
        };
        w.Activated += () => _chat?.RefreshUsage(_clock.Elapsed.TotalSeconds);   // limits used elsewhere since
        w.Closed += () => { if (_chatWindow == w) _chatWindow = null; };
        _chatWindow = w;
        _chat.Warm(_clock.Elapsed.TotalSeconds);        // for the "/" commands and the limits, and a quicker first answer
    }

    /// <summary>Every frame: run what came back to the loop, take the CLI's output, redraw what changed.</summary>
    private void ChatTick(double t)
    {
        _loopContext?.Drain();
        if (_chat == null) return;
        _chat.Pump(t);
        if (_chat.TakePermissionArrived() is { } tool && !ChatSeen(t))
        {
            // Out of sight, the chat waits on the user: say so like a session's "your turn".
            _eventFromChat = true;
            _eventSession = _chat.SessionId ?? "";
            Queue($"Waiting for your OK: {tool}", "Chat", t, stickyFor: ChatSticky);
            ChimeFor(t);
        }
        if (_chat.SessionChanged)
        {
            _chat.SessionChanged = false;
            _settings.ChatSession = _chat.SessionId;
            SaveSettings();
        }
        if (_chat.RemoteSessionsChanged)
        {
            _chat.RemoteSessionsChanged = false;
            _settings.ChatRemote = _chat.RemoteSessions.ToList();
            SaveSettings();
        }
        if (_chatWindow is not { IsReady: true } w) return;
        if (_chatTintShown != _scene.WaterColor)        // the glass follows the water, recoloured or not
        {
            _chatTintShown = _scene.WaterColor;
            w.SetTint(_scene.WaterColor);
        }
        if (_chat.CommandsChanged)
        {
            _chat.CommandsChanged = false;
            w.SetCommands(_chat.Commands);
        }
        if (_chat.UsageChanged)
        {
            _chat.UsageChanged = false;
            w.SetUsage(_chat.Limits, _chat.ContextUsed, _chat.ContextWindow);
        }
        if (_chat.SuggestionChanged)
        {
            _chat.SuggestionChanged = false;
            w.SetSuggestion(_chat.Suggestion);
        }
        if (!_chat.Changed || t - _chatFlushedAt < ChatFlushGap) return;
        _chatFlushedAt = t;
        _chat.Changed = false;
        if (_chatCleared) { w.Clear(_chatClearKeepsList); _chatCleared = _chatClearKeepsList = false; }
        foreach (var e in _chat.Entries)
            if (e.Dirty) { e.Dirty = false; w.Show(e); }
        string status = _chat.Waiting ? "Waiting for your answer" : _chat.Busy ? "Working… (Esc to stop)" : "";
        if (_chat.RemoteStatus is { Length: > 0 } remote) status = status.Length > 0 ? $"{status} · {remote}" : remote;
        if (_chat.Busy != _chatBusyShown || status != _chatStatusShown)
        {
            _chatBusyShown = _chat.Busy;
            _chatStatusShown = status;
            w.SetBusy(_chat.Busy, status);
        }
    }

    private const string ChatSticky = "\0chat";         // what a sticky line from the chat waits on: its window in front
    private bool _eventFromChat;                        // the hook event being handled is the chat's own session's
    private string _eventSession = "";                  // and its session

    /// <summary>A sticky line waits for the session's window to come to the front; the chat's is the chat window.</summary>
    private string StickyKey(string project) => _eventFromChat ? ChatSticky : project;

    /// <summary>
    /// The chat window is in view: open, not minimized, and at least half uncovered, as for the windows
    /// other sessions run in. Otherwise its session's steps and its finishing come through the cube.
    /// Reused for a second, since events come in bursts.
    /// </summary>
    private bool ChatSeen(double t)
    {
        if (_chatWindow is not { IsShown: true } w) return false;
        if (t - _chatSeenCache.at < SeenReuse) return _chatSeenCache.seen;
        var windows = WindowObstacles.CollectWithHandles(_hwnd);    // top of the z-order first
        int i = windows.FindIndex(x => x.Hwnd == w.Handle);
        bool seen = i >= 0 && UncoveredShare(windows, i) >= SeenShare;
        _chatSeenCache = (t, seen);
        return seen;
    }

    /// <summary><see cref="ChatSeen"/> worked out afresh, for a click: the window may have just been moved or covered.</summary>
    private bool ChatSeenNow()
    {
        _chatSeenCache.at = double.NegativeInfinity;
        return ChatSeen(_clock.Elapsed.TotalSeconds);
    }

    /// <summary>Whether a hook event's working folder is the chat's.</summary>
    private static bool IsChatFolder(string? cwd)
    {
        if (cwd == null) return false;
        try
        {
            return string.Equals(Path.GetFullPath(cwd).TrimEnd('\\', '/'), Path.GetFullPath(ClaudeChat.Folder).TrimEnd('\\', '/'),
                                 StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    /// <summary>
    /// A bubble that can be carried on in the chat: a quote from the notes, any of Claude's remarks (on a
    /// note or on a happening) or one of the toy's own lines that went by the weather or the event log; not
    /// the other built-in lines, notices or what a session is doing.
    /// </summary>
    private bool Chattable => CanChatAbout(_bubble) && !_claudeBubble;

    private bool CanChatAbout(Quote? q) => ChatEnabled && (q?.Note != null || q?.Key != null || q?.Cited == true);

    /// <summary>A line about the chat window's own work: a click opens that chat.</summary>
    private bool FromChat => ChatEnabled && _claudeBubble && _bubble?.ChatSession != null;

    /// <summary>A line about a session's work: a click switches to its window.</summary>
    private bool Jumpable => _claudeBubble && _bubble?.Jump != null && !FromChat;

    /// <summary>
    /// A click on a quote or a remark opens a new chat that begins with it, said to the user, for them to
    /// reply to. While Claude is still at work on the last chat it can't: the bubble says so instead. On a line
    /// about the chat window's work it opens that chat; on one about another session's work, it switches to that session's
    /// window (when none is found, the bubble just goes). Any other bubble is clicked away; a right-click sends any
    /// bubble away. A line with a link (the "now on version" one after an update) opens its page. A complaint
    /// about a broken panel puts that panel back up and says what was cut off.
    /// A single click rather than a double-click: a slow second click used to miss the bubble,
    /// already gone, and fall through to the window below.
    /// </summary>
    private void ClickBubble(double t)
    {
        if (_bubble is { Unsaid: { } unsaid } && !_claudeBubble)
        {
            ShowQuote(unsaid, t);                       // its panel back up, and the remark said this time
            return;
        }
        if (_bubble is { Link: { } url } && !_claudeBubble)
        {
            DismissBubble(t);
            Updater.OpenPage(url);
            return;
        }
        if (Jumpable && _bubble is { Jump: { } target })
        {
            DismissBubble(t);
            JumpTo(target);
            return;
        }
        if (FromChat && _bubble is { ChatSession: { } session })
        {
            DismissBubble(t);
            OpenChatSession(session, t);
            return;
        }
        if (Chattable && _bubble is { } q && !TakeToChat(q, t)) return;
        DismissBubble(t);
    }

    /// <summary>Begin a new chat with <paramref name="q"/>; false, saying so in a bubble, while Claude is still at work on the last one.</summary>
    private bool TakeToChat(Quote q, double t)
    {
        if (_chat is { Busy: true } or { Waiting: true })
        {
            ShowQuote(new Quote("Can't chat right now.", "Chat"), t);
            return false;
        }
        OpenChat(newTopic: true);
        if (q.Cited)
        {
            _chat!.Begin(new ChatOpening(q.Text, null, null, q.Source, BuiltIn: true));
            return true;
        }
        // A remark on a conversation has no note: which one, by when it was last active.
        string? from = q.Note == null ? $"{q.Source} · {q.Edited:MM-dd HH:mm}" : null;
        _chat!.Begin(new ChatOpening(q.Text, q.Title ?? q.Key, q.Note, from, q.Note == null ? q.Transcript : null));
        return true;
    }

    /// <summary>
    /// Open the chat window on a given session: the one in use as it is, or, if another is in use and idle,
    /// that one read back from its transcript (as picking it from the history does). Not while another is
    /// still at work: switching would stop it.
    /// </summary>
    private void OpenChatSession(string session, double t)
    {
        if (_chat is { } chat && chat.SessionId != session && (chat.Busy || chat.Waiting))
        {
            ShowQuote(new Quote("Another chat is still running.", "Chat"), t);
            return;
        }
        OpenChat(session: session);
    }

    /// <summary>
    /// Started with --chat: open the chat window as the menu item does. Needs only the CLI, not the
    /// double-click option (that one is about what a double-click does). Without the CLI, come over instead.
    /// </summary>
    private void OpenChatAsked()
    {
        if (!ClaudePicks.CliAvailable)
        {
            Log.Write("--chat: Claude Code's CLI not found; came over instead");
            if (ReadCursor() is { } here) { RevealForSummon(); _scene.Summon(here); _wasActive = true; }
            return;
        }
        OpenChat();
    }

    /// <summary>In the Claude group of Settings, shown only with the CLI installed.</summary>
    private void AddChatItems(IntPtr menu)
    {
        if (!ClaudePicks.CliAvailable) return;
        AppendMenu(menu, MF_STRING | (_settings.ClaudeChat ? MF_CHECKED : 0), MenuChatToggle, "Double-click to chat with Claude");
    }

    private bool OnChatMenu(int cmd)
    {
        switch (cmd)
        {
            case MenuChatToggle:
                _settings.ClaudeChat = !_settings.ClaudeChat;
                SaveSettings();
                return true;
            case MenuChatOpen:
                OpenChat();
                return true;
        }
        return false;
    }

    private void DisposeChat()
    {
        _chatWindow?.Close();
        _chat?.Dispose();
    }
}

/// <summary>Callbacks posted to the UI thread, run by its frame loop (which is woken for them).</summary>
internal sealed class LoopContext : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback d, object? state)> _queue = new();
    private readonly Action _wake;
    private readonly int _thread = Environment.CurrentManagedThreadId;

    public LoopContext(Action wake) => _wake = wake;

    public override void Post(SendOrPostCallback d, object? state)
    {
        _queue.Enqueue((d, state));
        _wake();
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (Environment.CurrentManagedThreadId == _thread) { d(state); return; }
        using var done = new ManualResetEventSlim();
        Post(s => { try { d(s); } finally { done.Set(); } }, state);
        done.Wait();
    }

    public override SynchronizationContext CreateCopy() => this;

    /// <summary>Run <paramref name="f"/> with this as the thread's context, so the async work it starts comes back here.</summary>
    public T Run<T>(Func<T> f)
    {
        var previous = Current;
        SetSynchronizationContext(this);
        try { return f(); }
        finally { SetSynchronizationContext(previous); }
    }

    /// <summary>Run what was posted, with this as the context, so awaits inside it come back here too.</summary>
    public void Drain()
    {
        if (_queue.IsEmpty) return;
        var previous = Current;
        SetSynchronizationContext(this);
        try { while (_queue.TryDequeue(out var w)) w.d(w.state); }
        finally { SetSynchronizationContext(previous); }
    }
}
