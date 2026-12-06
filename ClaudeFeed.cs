using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;

namespace DeskShardling;

/// <summary>
/// Claude Code hook events, received over a named pipe. Each hook run (<c>DeskShardling.exe --hook</c>)
/// connects, writes the event JSON it got on stdin, and disconnects. Waiting for a connection costs nothing;
/// messages queue here until the window's loop takes them.
/// </summary>
internal sealed class ClaudeFeed : IDisposable
{
    public const string PipeName = "DeskShardling.Claude";
    private const int MaxMessage = 256 * 1024;          // events are a few KB; drop anything absurd

    private readonly ConcurrentQueue<string> _messages = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Action _wake;

    public ClaudeFeed(Action wake)
    {
        _wake = wake;
        _ = Listen();
    }

    public bool TryTake(out string json) => _messages.TryDequeue(out json!);

    public bool HasMessages => !_messages.IsEmpty;

    private async Task Listen()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(PipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;                                 // pipe can't be made: no Claude feed this run
            }
            try { await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false); }
            catch (Exception e) when (e is OperationCanceledException or IOException)
            {
                server.Dispose();
                if (_stop.IsCancellationRequested) return;
                continue;
            }
            _ = Read(server);                           // a new instance listens while this one is read
        }
    }

    private async Task Read(NamedPipeServerStream server)
    {
        using (server)
        {
            try
            {
                using var buffer = new MemoryStream();
                var chunk = new byte[8192];
                int n;
                while ((n = await server.ReadAsync(chunk, _stop.Token).ConfigureAwait(false)) > 0)
                {
                    buffer.Write(chunk, 0, n);
                    if (buffer.Length > MaxMessage) return;
                }
                if (buffer.Length == 0) return;
                _messages.Enqueue(System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
                _wake();
            }
            catch (Exception e) when (e is OperationCanceledException or IOException) { }
        }
    }

    /// <summary>
    /// The hook side: pass this process's stdin to the running toy. Quietly does nothing when no toy is
    /// listening, so a hook never fails or holds Claude up.
    /// </summary>
    public static void Forward()
    {
        try
        {
            using var input = Console.OpenStandardInput();
            using var data = new MemoryStream();
            input.CopyTo(data);
            if (data.Length == 0 || data.Length > MaxMessage) return;
            Send(WithProjectDir(data.ToArray()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Send(byte[] data)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(500);
            client.Write(data);
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Started with no arguments but a hook event piped in: a Claude Code too old for the hook's "args"
    /// ran the exe bare. Pass the event on as <c>--hook</c> would, rather than open another
    /// cube on every tool call. Normal starts (Explorer, the Run key, a console) have no pipe or file on
    /// stdin; anything else that does is read for at most a second and, if it isn't an event, ignored.
    /// </summary>
    public static bool ForwardStray()
    {
        var handle = GetStdHandle(StdInput);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return false;
        uint type = GetFileType(handle);
        if (type != FileTypeDisk && type != FileTypePipe) return false;

        var read = Task.Run(() =>
        {
            using var input = Console.OpenStandardInput();
            using var data = new MemoryStream();
            var chunk = new byte[8192];
            int n;
            while ((n = input.Read(chunk, 0, chunk.Length)) > 0 && data.Length <= MaxMessage) data.Write(chunk, 0, n);
            return data.ToArray();
        });
        byte[] bytes;
        try
        {
            if (!read.Wait(1000)) return false;
            bytes = read.Result;
        }
        catch (AggregateException) { return false; }
        if (bytes.Length == 0 || bytes.Length > MaxMessage) return false;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(bytes);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("hook_event_name", out _)) return false;
        }
        catch (System.Text.Json.JsonException) { return false; }
        Send(WithProjectDir(bytes));
        return true;
    }

    /// <summary>
    /// The event with the session's project folder added as "project_dir": CLAUDE_PROJECT_DIR, which Claude
    /// Code gives its hooks. Unlike the event's "cwd" it stays put when a command changes directory, so a
    /// session that went into bin\Release is still the project its window names. Unchanged without it.
    /// </summary>
    private static byte[] WithProjectDir(byte[] data)
    {
        if (Environment.GetEnvironmentVariable("CLAUDE_PROJECT_DIR") is not { Length: > 0 } dir) return data;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(data) is not System.Text.Json.Nodes.JsonObject o) return data;
            o["project_dir"] = dir;
            return System.Text.Encoding.UTF8.GetBytes(o.ToJsonString());
        }
        catch (System.Text.Json.JsonException) { return data; }
    }

    private const int StdInput = -10;
    private const uint FileTypeDisk = 1, FileTypePipe = 3;
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int which);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern uint GetFileType(IntPtr handle);

    public void Dispose() => _stop.Cancel();
}
