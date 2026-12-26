using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Markdig;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.Web.WebView2.Core;

namespace DeskShardling;

/// <summary>
/// The chat window: a plain top-level window holding a WebView2 that shows the conversation and takes
/// the user's messages. Everything it shows is rendered here (Markdown to HTML with raw HTML disabled),
/// so the page carries no script libraries. Made when opened and destroyed when closed, which frees the
/// browser processes; the conversation itself lives in <see cref="ClaudeChat"/>.
/// </summary>
internal sealed class ChatWindow
{
    private const string ClassName = "DeskShardlingChat";
    private const int WidthDip = 480, HeightDip = 640, MinWidthDip = 320, MinHeightDip = 300, GapDip = 60;
    private static bool _registered;
    private static NativeWindow.RECT? _lastRect;        // where it was when last closed, this run
    private static readonly MarkdownPipeline Markdown = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();
    private static readonly Lazy<string> Page = new(LoadPage);
    // The app's icon for the title bar and taskbar, loaded once (each open would otherwise leak a pair).
    private static readonly Lazy<(IntPtr big, IntPtr small)> Icons = new(() =>
        Environment.ProcessPath is { } exe && NativeWindow.ExtractIconEx(exe, 0, out var big, out var small, 1) > 0
            ? (big, small) : (IntPtr.Zero, IntPtr.Zero));

    private static readonly NativeWindow.WndProc ClassProc = StaticProc;   // kept alive: native code calls it
    private IntPtr _hwnd;
    private CoreWebView2Controller? _controller;
    private bool _pageLoaded;
    private (CoreWebView2ScriptDialogOpeningEventArgs args, CoreWebView2Deferral deferral)? _dialog;   // a confirm() to show

    /// <summary>The text, and the pasted images as data URLs (null: none).</summary>
    public event Action<string, List<string>?>? SendRequested;
    public event Action? StopRequested, NewChatRequested, Ready, Closed;
    /// <summary>The window came to the front (opened, clicked, or switched to).</summary>
    public event Action? Activated;
    public event Action<int, bool>? PermissionAnswered;
    /// <summary>A button on an MCP card: the server, and "login" or "reconnect".</summary>
    public event Action<string, string>? McpRequested;
    public event Action? HistoryRequested;
    public event Action<string>? OpenRequested, DeleteRequested, RestoreRequested;

    /// <summary>The page is up and listening.</summary>
    public bool IsReady { get; private set; }
    public bool IsOpen => _hwnd != IntPtr.Zero;
    public IntPtr Handle => _hwnd;
    /// <summary>Open and not minimized.</summary>
    public bool IsShown => IsOpen && !NativeWindow.IsIconic(_hwnd);

    public static string DataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShardling", "WebView2");

    /// <summary>Open beside the point (screen pixels: the cube), or where it was last closed.</summary>
    public ChatWindow(int anchorX, int anchorY)
    {
        var inst = NativeWindow.GetModuleHandle(null);
        if (!_registered)
        {
            var wc = new NativeWindow.WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<NativeWindow.WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(ClassProc),
                hInstance = inst,
                hCursor = NativeWindow.LoadCursor(IntPtr.Zero, 32512),
                hbrBackground = NativeWindow.GetStockObject(4),          // black until the page draws
                lpszClassName = ClassName,
            };
            NativeWindow.RegisterClassEx(ref wc);
            _registered = true;
        }
        // The last place only while its title bar is on a monitor still attached (one unplugged since would hide it).
        var r = _lastRect is { } last && NativeWindow.MonitorFromPoint(
            new NativeWindow.POINT { X = (last.Left + last.Right) / 2, Y = last.Top + 10 }, 0) != IntPtr.Zero
            ? last : Place(anchorX, anchorY);
        _hwnd = NativeWindow.CreateWindowEx(0, ClassName, "Claude", NativeWindow.WS_OVERLAPPEDWINDOW,
            r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
        Windows[_hwnd] = this;
        ApplyTheme();
        if (Icons.Value is { big: var big, small: var small } && big != IntPtr.Zero)
        {
            NativeWindow.SendMessage(_hwnd, NativeWindow.WM_SETICON, new IntPtr(1), big);
            NativeWindow.SendMessage(_hwnd, NativeWindow.WM_SETICON, IntPtr.Zero, small);
        }
        NativeWindow.ShowWindow(_hwnd, NativeWindow.SW_SHOW);
        NativeWindow.SetForegroundWindow(_hwnd);
        InitWebView();
    }

    /// <summary>A window size for the monitor at the anchor, beside it on whichever side has room.</summary>
    private static NativeWindow.RECT Place(int x, int y)
    {
        var mon = NativeWindow.MonitorFromPoint(new NativeWindow.POINT { X = x, Y = y }, 2);
        var info = new NativeWindow.MONITORINFO { cbSize = Marshal.SizeOf<NativeWindow.MONITORINFO>() };
        NativeWindow.GetMonitorInfo(mon, ref info);
        var work = info.rcWork;
        float s = NativeWindow.GetDpiForMonitor(mon, 0, out uint dpi, out _) == 0 ? dpi / 96f : 1;
        int w = Math.Min((int)(WidthDip * s), work.Right - work.Left), h = Math.Min((int)(HeightDip * s), work.Bottom - work.Top);
        int gap = (int)(GapDip * s);
        int left = x + gap + w <= work.Right ? x + gap : x - gap - w;
        left = Math.Clamp(left, work.Left, work.Right - w);
        int top = Math.Clamp(y - h / 2, work.Top, work.Bottom - h);
        return new NativeWindow.RECT { Left = left, Top = top, Right = left + w, Bottom = top + h };
    }

    public void Activate()
    {
        if (!IsOpen) return;
        if (NativeWindow.IsIconic(_hwnd)) NativeWindow.ShowWindow(_hwnd, NativeWindow.SW_RESTORE);
        NativeWindow.SetForegroundWindow(_hwnd);
        Post(new JsonObject { ["type"] = "focus" });
    }

    public void Close()
    {
        if (IsOpen) NativeWindow.DestroyWindow(_hwnd);
    }

    /// <summary>Empty the page; the history list closes unless <paramref name="keepHistory"/>.</summary>
    public void Clear(bool keepHistory) => Post(new JsonObject { ["type"] = "clear", ["keepHistory"] = keepHistory });

    /// <summary>The commands offered when the message starts with "/".</summary>
    public void SetCommands(IEnumerable<(string name, string description, string hint)> commands)
    {
        var list = new JsonArray();
        foreach (var (name, description, hint) in commands)
            list.Add(new JsonObject { ["name"] = name, ["description"] = description, ["hint"] = hint });
        Post(new JsonObject { ["type"] = "commands", ["items"] = list });
    }

    /// <summary>
    /// Accent the page with the hue of the cube's water (its main button, the user's messages, steps). Only the
    /// hue and a capped saturation: the page picks the lightness for its theme, so text on it stays readable.
    /// </summary>
    public void SetTint(Rgb water)
    {
        float r = water.R / 255f, g = water.G / 255f, b = water.B / 255f;
        float max = MathF.Max(r, MathF.Max(g, b)), min = MathF.Min(r, MathF.Min(g, b)), d = max - min, l = (max + min) / 2;
        float sat = d < 1e-4f ? 0 : d / (1 - MathF.Abs(2 * l - 1));
        float hue = d < 1e-4f ? 0 : max == r ? 60 * (((g - b) / d % 6 + 6) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        Post(new JsonObject { ["type"] = "tint", ["hue"] = MathF.Round(hue), ["sat"] = MathF.Round(MathF.Min(sat, 0.65f) * 100) });
    }

    /// <summary>Windows' app theme: dark unless apps are set to light (the page follows it by itself).</summary>
    private static bool DarkTheme()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is not int light || light == 0;
    }

    /// <summary>
    /// The title bar and border in the app theme, the colour of the page's toolbar (set outright: with
    /// "accent colour on title bars" on, dark mode alone would leave it the accent colour); and the page's
    /// colour before it loads.
    /// </summary>
    private void ApplyTheme()
    {
        bool dark = DarkTheme();
        int on = dark ? 1 : 0;
        int caption = dark ? 0x181818 : 0xF8F8F8, text = dark ? 0xE8E4E2 : 0x28231F, border = dark ? 0x2E2E2E : 0xDDDDDD; // BGR
        NativeWindow.DwmSetWindowAttribute(_hwnd, 20, ref on, sizeof(int));            // DWMWA_USE_IMMERSIVE_DARK_MODE
        NativeWindow.DwmSetWindowAttribute(_hwnd, 35, ref caption, sizeof(int));       // DWMWA_CAPTION_COLOR
        NativeWindow.DwmSetWindowAttribute(_hwnd, 36, ref text, sizeof(int));          // DWMWA_TEXT_COLOR
        NativeWindow.DwmSetWindowAttribute(_hwnd, 34, ref border, sizeof(int));        // DWMWA_BORDER_COLOR
        if (_controller != null) _controller.DefaultBackgroundColor = PageColor(dark);
    }

    private static System.Drawing.Color PageColor(bool dark) =>
        dark ? System.Drawing.Color.FromArgb(255, 0x1F, 0x1F, 0x1F) : System.Drawing.Color.White;

    /// <summary>Show the list of earlier chats, newest first.</summary>
    /// <param name="deleted">Those in the Recycle Bin, listed below the rest.</param>
    /// <param name="refresh">The list is open already: keep its view and where it is scrolled to.</param>
    public void ShowHistory(IEnumerable<(string id, string title, DateTime when)> items, string? current,
                            IEnumerable<(string id, string title, DateTime when)> deleted, bool refresh = false)
    {
        static JsonArray ToJson(IEnumerable<(string id, string title, DateTime when)> rows)
        {
            var list = new JsonArray();
            foreach (var (id, title, when) in rows)
                list.Add(new JsonObject { ["id"] = id, ["title"] = title, ["when"] = when.ToString("yyyy-MM-dd HH:mm") });
            return list;
        }
        Post(new JsonObject
        {
            ["type"] = "history", ["items"] = ToJson(items), ["current"] = current,
            ["deleted"] = ToJson(deleted), ["refresh"] = refresh,
        });
    }

    /// <summary>
    /// The input box fills with what is left of the plan's tighter usage window; hovering it lists both windows
    /// and the context in use. No fill until the CLI has reported the limits.
    /// </summary>
    public void SetUsage(ChatLimits? limits, long contextUsed, long contextWindow)
    {
        var lines = new List<string>();
        if (limits?.FiveHour is { } five) lines.Add("5-hour limit: " + Describe(five));
        if (limits?.SevenDay is { } seven) lines.Add("Weekly limit: " + Describe(seven));
        if (contextUsed > 0)
            lines.Add($"Context: {Tokens(contextUsed)}" + (contextWindow > 0 ? $" of {Tokens(contextWindow)}" : ""));
        var message = new JsonObject { ["type"] = "usage", ["tip"] = string.Join("\n", lines) };
        if (limits?.Tighter is { } tight)
        {
            message["left"] = Math.Round(1 - tight.Used, 3);
            // Used up: an empty box would look like no reading at all, so the placeholder says so, and when it lifts.
            if (limits.Rejected || tight.Used >= 1)
                message["out"] = "Limit reached" + (tight.Resets is { } at ? " · resets " + When(at) : "");
        }
        Post(message);
    }

    private static string Describe(ChatWindowUse use)
    {
        string text = $"{use.Used:P0} used";
        return use.Resets is { } at ? $"{text}, resets {When(at)}" : text;
    }

    private static string When(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        return local.Date == DateTime.Today ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
                                            : local.ToString("ddd M/d HH:mm", CultureInfo.InvariantCulture);
    }

    private static string Tokens(long n) =>
        n >= 1_000_000 ? $"{n / 1e6:0.#}M" : n >= 1000 ? $"{n / 1e3:0}k" : n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The CLI's suggested next message, shown as the input box's placeholder ("" for none).</summary>
    public void SetSuggestion(string text) => Post(new JsonObject { ["type"] = "suggest", ["text"] = text });

    public void SetBusy(bool busy, string status) =>
        Post(new JsonObject { ["type"] = "busy", ["on"] = busy, ["text"] = status });

    public void Show(ChatEntry e) =>
        Post(new JsonObject { ["type"] = "entry", ["id"] = e.Id, ["kind"] = e.Kind.ToString(), ["html"] = Render(e) });

    private static string Render(ChatEntry e)
    {
        string Enc(string s) => WebUtility.HtmlEncode(s);
        switch (e.Kind)
        {
            case ChatKind.Assistant:
                return RenderMarkdown(e.Text);
            case ChatKind.Step:
                return Enc(e.Text);
            case ChatKind.Info when e.Link is { } link && IsWebUrl(link.Url):
                return $"{Enc(e.Text)} <a href=\"{Enc(link.Url)}\">{Enc(link.Label)}</a>";
            case ChatKind.User when e.Images is { Count: > 0 } images:
            {
                // Only images the page or a transcript gave as data URLs; nothing that would fetch from elsewhere.
                string html = "<div class=\"imgs\">" + string.Concat(images.Where(u => u.StartsWith("data:image/", StringComparison.Ordinal))
                                                                      .Select(u => $"<img src=\"{Enc(u)}\">")) + "</div>";
                return e.Text.Length > 0 ? html + Enc(e.Text) : html;
            }
            case ChatKind.Opening:
            {
                string html = e.About != null ? $"<blockquote>{Enc(e.About)}</blockquote>" : "";
                html += $"<div class=\"said\">{Enc(e.Text)}</div>";
                // A note's path shows as its file name; a happening's source ("Teams · 12-08 22:00") as it is.
                if (e.Note != null)
                    html += $"<div class=\"src\" title=\"{Enc(e.Note)}\">{Enc(Path.IsPathFullyQualified(e.Note) ? Path.GetFileName(e.Note) : e.Note)}</div>";
                return html;
            }
            case ChatKind.Permission:
            {
                var lines = e.Text.Split('\n', 3);
                string html = $"<div class=\"tool\">Allow {Enc(lines[0])}?</div>";
                if (lines.Length > 1 && lines[1].Length > 0) html += $"<div>{Enc(lines[1])}</div>";
                if (lines.Length > 2 && lines[2].Length > 0) html += $"<pre><code>{Enc(lines[2])}</code></pre>";
                html += e.Answer == null
                    ? $"<div class=\"buttons\"><button class=\"primary\" data-perm=\"{e.Id}\" data-allow=\"1\">Allow</button>" +
                      $"<button data-perm=\"{e.Id}\" data-allow=\"0\">Deny</button></div>"
                    : $"<div class=\"answer\">{Enc(e.Answer)}</div>";
                return html;
            }
            case ChatKind.Mcp:
            {
                var rows = e.McpRows ?? new List<ChatMcpRow>();
                string html = "<div class=\"tool\">MCP servers</div>";
                if (rows.Count == 0) html += "<div class=\"answer\">Checking…</div>";
                foreach (var r in rows)
                {
                    if (r.Unused) continue;
                    html += $"<div class=\"row\"><span class=\"name\">{Enc(r.Name)}</span><span class=\"state\">{Enc(r.State)}</span>";
                    foreach (var (action, label) in r.Buttons)
                        html += $"<button data-mcp=\"{Enc(r.Name)}\" data-act=\"{Enc(action)}\">{Enc(label)}</button>";
                    html += "</div>";
                }
                var unused = rows.Where(r => r.Unused).Select(r => r.Name.StartsWith("claude.ai ", StringComparison.Ordinal) ? r.Name[10..] : r.Name).ToList();
                if (unused.Count > 0) html += $"<div class=\"answer\">Not set up on claude.ai: {Enc(string.Join(", ", unused))}</div>";
                return html;
            }
            default:
                return Enc(e.Text);
        }
    }

    /// <summary>
    /// Claude's Markdown as HTML: raw HTML is off, and links and images keep only http(s) addresses, so a
    /// "javascript:" link (which navigation events never see) can't run script in the page.
    /// </summary>
    private static string RenderMarkdown(string text)
    {
        var doc = Markdig.Markdown.Parse(text, Markdown);
        foreach (var link in doc.Descendants<LinkInline>())
            if (!IsWebUrl(link.Url)) link.Url = "";
        foreach (var auto in doc.Descendants<AutolinkInline>())
            if (!auto.IsEmail && !IsWebUrl(auto.Url)) auto.Url = "";
        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        Markdown.Setup(renderer);
        renderer.Render(doc);
        writer.Flush();
        return writer.ToString();
    }

    private static bool IsWebUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";

    private void Post(JsonObject message)
    {
        if (!IsReady || _controller == null) return;
        try { _controller.CoreWebView2.PostWebMessageAsJson(message.ToJsonString()); }
        catch (Exception e) when (e is COMException or InvalidOperationException) { }
    }

    private static string LoadPage()
    {
        using var s = typeof(ChatWindow).Assembly.GetManifestResourceStream("DeskShardling.assets.chat.html");
        if (s == null) return "<p>chat.html missing</p>";
        using var reader = new StreamReader(s);
        return reader.ReadToEnd();
    }

    private async void InitWebView()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, DataFolder);
            if (!IsOpen) return;
            var controller = await env.CreateCoreWebView2ControllerAsync(_hwnd);
            if (!IsOpen) { controller.Close(); return; }
            _controller = controller;
            controller.DefaultBackgroundColor = PageColor(DarkTheme());
            Resize();
            var wv = controller.CoreWebView2;
            wv.Settings.IsStatusBarEnabled = false;
            wv.Settings.AreDevToolsEnabled = false;
            wv.Settings.AreBrowserAcceleratorKeysEnabled = false;   // no F5 / Ctrl+R wiping the conversation
            // The page's confirm() as a Windows message box titled like the window, not Chromium's dialog
            // naming the page's address. Shown from the window's own message, not inside this event.
            wv.Settings.AreDefaultScriptDialogsEnabled = false;
            wv.ScriptDialogOpening += (_, e) =>
            {
                if (e.Kind != CoreWebView2ScriptDialogKind.Confirm || _dialog != null) return;
                _dialog = (e, e.GetDeferral());
                NativeWindow.PostMessage(_hwnd, NativeWindow.WM_APP_DIALOG, IntPtr.Zero, IntPtr.Zero);
            };
            wv.WebMessageReceived += OnWebMessage;
            // Links open in the browser; the page itself never navigates away.
            wv.NavigationStarting += (_, e) =>
            {
                if (!_pageLoaded) return;
                e.Cancel = true;
                OpenExternal(e.Uri);
            };
            wv.NavigationCompleted += (_, _) => _pageLoaded = true;
            wv.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                OpenExternal(e.Uri);
            };
            wv.NavigateToString(Page.Value);
            controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or COMException or InvalidOperationException
                                      or UnauthorizedAccessException or ArgumentException or IOException)
        {
            if (!IsOpen) return;
            string why = e is WebView2RuntimeNotFoundException
                ? "The chat window needs the Microsoft Edge WebView2 Runtime, which isn't installed."
                : $"The chat window couldn't start: {e.Message}";
            NativeWindow.MessageBox(_hwnd, why, "DeskShardling", 0x30);
            Close();
        }
    }

    /// <summary>Open a web address in the default browser; anything else is ignored.</summary>
    internal static void OpenExternal(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return;
        try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            var m = doc.RootElement;
            switch (m.GetProperty("type").GetString())
            {
                case "ready":
                    IsReady = true;
                    Ready?.Invoke();
                    Post(new JsonObject { ["type"] = "focus" });
                    break;
                case "send":
                {
                    List<string>? images = null;
                    if (m.TryGetProperty("images", out var im) && im.ValueKind == JsonValueKind.Array)
                        foreach (var i in im.EnumerateArray())
                            if (i.GetString() is { } url) (images ??= new()).Add(url);
                    SendRequested?.Invoke(m.GetProperty("text").GetString() ?? "", images);
                    break;
                }
                case "stop": StopRequested?.Invoke(); break;
                case "new": NewChatRequested?.Invoke(); break;
                case "perm": PermissionAnswered?.Invoke(m.GetProperty("id").GetInt32(), m.GetProperty("allow").GetBoolean()); break;
                case "mcp": McpRequested?.Invoke(m.GetProperty("server").GetString() ?? "", m.GetProperty("action").GetString() ?? ""); break;
                case "history": HistoryRequested?.Invoke(); break;
                case "link": OpenExternal(m.GetProperty("href").GetString() ?? ""); break;
                case "open": OpenRequested?.Invoke(m.GetProperty("id").GetString() ?? ""); break;
                case "delete": DeleteRequested?.Invoke(m.GetProperty("id").GetString() ?? ""); break;
                case "restore": RestoreRequested?.Invoke(m.GetProperty("id").GetString() ?? ""); break;
                case "drop":
                    var paths = new List<string>();
                    if (args.AdditionalObjects is { } objects)
                        foreach (var o in objects)
                            if (o is CoreWebView2File f) paths.Add(f.Path.Contains(' ') ? $"\"{f.Path}\"" : f.Path);
                    if (paths.Count > 0) Post(new JsonObject { ["type"] = "insert", ["text"] = string.Join(" ", paths) });
                    break;
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { }
    }

    private void Resize()
    {
        if (_controller == null || !NativeWindow.GetClientRect(_hwnd, out var r)) return;
        _controller.Bounds = new System.Drawing.Rectangle(0, 0, r.Right - r.Left, r.Bottom - r.Top);
    }

    // One window class, any number of windows (in practice one): route to the instance.
    private static readonly Dictionary<IntPtr, ChatWindow> Windows = new();

    private static IntPtr StaticProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam) =>
        Windows.TryGetValue(hwnd, out var w) ? w.WindowProc(hwnd, msg, wParam, lParam) : NativeWindow.DefWindowProc(hwnd, msg, wParam, lParam);


    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            switch (msg)
            {
                case NativeWindow.WM_SIZE:
                    Resize();
                    if (_controller != null) _controller.IsVisible = wParam.ToInt64() != 1;    // SIZE_MINIMIZED: let it rest
                    return IntPtr.Zero;
                case NativeWindow.WM_MOVE:
                    _controller?.NotifyParentWindowPositionChanged();
                    return IntPtr.Zero;
                case NativeWindow.WM_SETTINGCHANGE:
                    // Switched between light and dark: the title bar follows (the page does by itself).
                    if (Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet") ApplyTheme();
                    break;
                case NativeWindow.WM_ACTIVATE:
                    if ((wParam.ToInt64() & 0xFFFF) != 0)
                    {
                        _controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
                        Activated?.Invoke();
                    }
                    break;
                case NativeWindow.WM_APP_DIALOG when _dialog is var (args, deferral):
                    _dialog = null;
                    if (NativeWindow.MessageBox(_hwnd, args.Message, "Claude", 0x31) == 1) args.Accept();   // OK/Cancel, warning; IDOK
                    deferral.Complete();
                    break;
                case NativeWindow.WM_GETMINMAXINFO:
                {
                    float s = NativeWindow.GetDpiForWindow(hwnd) / 96f;
                    if (s <= 0) s = 1;
                    Marshal.WriteInt32(lParam, 24, (int)(MinWidthDip * s));    // ptMinTrackSize
                    Marshal.WriteInt32(lParam, 28, (int)(MinHeightDip * s));
                    return IntPtr.Zero;
                }
                case NativeWindow.WM_DESTROY:
                    if (NativeWindow.GetWindowRect(hwnd, out var rect) && !NativeWindow.IsIconic(hwnd)) _lastRect = rect;
                    _controller?.Close();
                    _controller = null;
                    IsReady = false;
                    Windows.Remove(hwnd);
                    _hwnd = IntPtr.Zero;
                    Closed?.Invoke();
                    return IntPtr.Zero;
            }
        }
        catch (Exception e) when (e is COMException or InvalidOperationException) { }
        return NativeWindow.DefWindowProc(hwnd, msg, wParam, lParam);
    }
}

/// <summary>Win32 calls for an ordinary top-level window (the toy's own window needs none of these).</summary>
internal static class NativeWindow
{
    public const int WS_OVERLAPPEDWINDOW = 0x00CF0000, SW_SHOW = 5, SW_RESTORE = 9;
    public const uint WM_MOVE = 0x3, WM_SIZE = 0x5, WM_ACTIVATE = 0x6, WM_DESTROY = 0x2, WM_GETMINMAXINFO = 0x24, WM_SETICON = 0x80,
                       WM_SETTINGCHANGE = 0x1A, WM_APP_DIALOG = 0x8000 + 1;

    public delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEX
    {
        public int cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName, lpszClassName; public IntPtr hIconSm;
    }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("gdi32.dll")] public static extern IntPtr GetStockObject(int i);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern IntPtr LoadCursor(IntPtr inst, int id);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO info);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr mon, int type, out uint dpiX, out uint dpiY);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern uint ExtractIconEx(string file, int index, out IntPtr large, out IntPtr small, uint n);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string? name);
}
