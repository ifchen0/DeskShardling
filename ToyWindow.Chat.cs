using System.Collections.Concurrent;
using System.IO;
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
    private string _chatStatusShown = "";
    private Rgb? _chatTintShown;
    private LoopContext? _loopContext;

    private bool ChatEnabled => _settings.ClaudeChat && ClaudePicks.CliAvailable;

    /// <summary>
    /// Async continuations (the chat window's set-up) come back to this thread's loop, not a pool thread:
    /// the WebView2 objects may only be touched here.
    /// </summary>
    private void InitLoopContext()
    {
        _loopContext = new LoopContext(() => PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero));
        SynchronizationContext.SetSynchronizationContext(_loopContext);
    }

    private void OpenChat()
    {
        _chat ??= new ClaudeChat(() => PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero), _settings.ChatSession);
        _chat.LoadTranscript();
        if (_chatWindow is { IsOpen: true } open) { open.Activate(); return; }
        var at = ToPx(_scene.P.X, _scene.P.Y);
        var w = new ChatWindow((int)at.X, (int)at.Y);
        w.SendRequested += text => _chat?.Send(text);
        w.StopRequested += () => _chat?.Interrupt();
        w.NewChatRequested += () => { _chat?.NewChat(); _chatCleared = true; };
        w.PermissionAnswered += (id, allow) => _chat?.Answer(id, allow);
        w.HistoryRequested += () => w.ShowHistory(ChatTranscript.List(ClaudeChat.Folder), _chat?.SessionId);
        w.OpenRequested += id =>
        {
            if (_chat == null || id.Length == 0 || id == _chat.SessionId) return;
            _chat.Open(id);
            _chatCleared = true;
        };
        w.Ready += () =>
        {
            if (_chat == null) return;
            foreach (var e in _chat.Entries) e.Dirty = true;
            _chat.Changed = true;
            _chatBusyShown = !_chat.Busy;               // send the state afresh
            _chatTintShown = null;
        };
        w.Closed += () => { if (_chatWindow == w) _chatWindow = null; };
        _chatWindow = w;
    }

    /// <summary>Every frame: run what came back to the loop, take the CLI's output, redraw what changed.</summary>
    private void ChatTick(double t)
    {
        _loopContext?.Drain();
        if (_chat == null) return;
        _chat.Pump(t);
        if (_chat.SessionChanged)
        {
            _chat.SessionChanged = false;
            _settings.ChatSession = _chat.SessionId;
            SaveSettings();
        }
        if (_chatWindow is not { IsReady: true } w) return;
        if (_chatTintShown != _scene.WaterColor)        // the glass follows the water, recoloured or not
        {
            _chatTintShown = _scene.WaterColor;
            w.SetTint(_scene.WaterColor);
        }
        if (!_chat.Changed || t - _chatFlushedAt < ChatFlushGap) return;
        _chatFlushedAt = t;
        _chat.Changed = false;
        if (_chatCleared) { _chatCleared = false; w.Clear(); }
        foreach (var e in _chat.Entries)
            if (e.Dirty) { e.Dirty = false; w.Show(e); }
        bool waiting = _chat.Entries.Exists(e => e is { Kind: ChatKind.Permission, Answer: null });
        string status = waiting ? "Waiting for your answer" : _chat.Busy ? "Working… (Esc to stop)" : "";
        if (_chat.Busy != _chatBusyShown || status != _chatStatusShown)
        {
            _chatBusyShown = _chat.Busy;
            _chatStatusShown = status;
            w.SetBusy(_chat.Busy, status);
        }
    }

    /// <summary>A hook event from the chat's own session while its window is up: already on screen there.</summary>
    private bool FromShownChat(string? cwd)
    {
        if (cwd == null || _chatWindow is not { IsShown: true }) return false;
        try
        {
            return string.Equals(Path.GetFullPath(cwd).TrimEnd('\\', '/'), Path.GetFullPath(ClaudeChat.Folder).TrimEnd('\\', '/'),
                                 StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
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

    public void Drain()
    {
        while (_queue.TryDequeue(out var w)) w.d(w.state);
    }
}
