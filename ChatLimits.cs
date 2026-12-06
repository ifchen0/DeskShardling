using System.Globalization;
using System.Text.Json;

namespace DeskShardling;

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
