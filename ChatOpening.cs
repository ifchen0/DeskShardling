using System.Text;

namespace DeskShardling;

/// <summary>
/// The speech bubble a chat began with: the line it said (a quote from the notes, or Claude's remark on a note
/// line or on something that happened lately), the line a remark was about, and where that came from: the
/// note's path, or for a happening what it was and when (such as "Teams · 12-08 22:00") and the transcript it
/// was read from. It goes to Claude ahead of the user's first message in a tagged block, so the transcript
/// keeps it and the chat can show it again as the opening line.
/// </summary>
/// A built-in line that went by something real (the weather, an event in the Windows event log) has From set
/// to its caption, naming that source, and BuiltIn set.
internal sealed partial record ChatOpening(string Said, string? About, string? Note, string? From = null, string? Transcript = null,
                                           bool BuiltIn = false)
{
    private const string Open = "<desk-bubble", Close = "</desk-bubble>";

    /// <summary>Where the line came from, as the chat shows it.</summary>
    public string? Source => Note ?? From;

    public string Format()
    {
        var sb = new StringBuilder();
        if (Note != null)
        {
            sb.Append($"{Open} note=\"{Esc(Note)}\">\n");
            sb.Append("What a speech bubble on my desk just showed me; my reply follows.\n");
        }
        else if (BuiltIn)
        {
            sb.Append($"{Open} line=\"{Esc(From ?? "")}\">\n");
            sb.Append("One of the desk toy's own built-in lines, shown in a speech bubble on my desk; my reply follows. " +
                      "It was picked because of the source named above: Open-Meteo is the current weather where my IP " +
                      "address places me; " +
                      "Event Viewer is an event in my Windows System event log (provider, event ID, local time), " +
                      "which you can look up with Get-WinEvent if you need its details.\n");
        }
        else
        {
            string file = Transcript != null ? $" transcript=\"{Esc(Transcript)}\"" : "";
            sb.Append($"{Open} from=\"{Esc(From ?? "")}\"{file}>\n");
            sb.Append("What a speech bubble on my desk just showed me, about something from my recent work " +
                      "(read from my own Claude Code sessions); my reply follows.\n");
            if (Transcript != null)
                sb.Append("The session it came from is in the transcript file named above (JSON lines, often large): " +
                          "search it for the matter rather than reading it whole, if you need what led up to it.\n");
        }
        if (About != null)
            sb.Append("The note-line says what the remark is about; it may be a summary rather than words from the source.\n" +
                      $"<note-line>{Esc(About)}</note-line>\n<your-remark>{Esc(Said)}</your-remark>\n");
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
        var attr = SourceAttr().Match(block);
        var line = Tagged("note-line", block);
        if (!attr.Success || line == null) return false;
        string value = Unesc(attr.Groups[2].Value);
        bool note = attr.Groups[1].Value == "note";
        string? transcript = attr.Groups[3].Success ? Unesc(attr.Groups[3].Value) : null;
        var remark = Tagged("your-remark", block);
        opening = new ChatOpening(remark ?? line, remark != null ? line : null, note ? value : null, note ? null : value, transcript,
                                  BuiltIn: attr.Groups[1].Value == "line");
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

    [System.Text.RegularExpressions.GeneratedRegex("^<desk-bubble (note|from|line)=\"([^\"]*)\"(?: transcript=\"([^\"]*)\")?>")]
    private static partial System.Text.RegularExpressions.Regex SourceAttr();
}
