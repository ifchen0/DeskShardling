using System.Text;

namespace DeskShardling;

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
