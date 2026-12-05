using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeskShardling;

/// <summary>
/// The Claude Code hooks that feed <see cref="ClaudeFeed"/>, kept in the user's Claude Code settings
/// (~/.claude/settings.json). Only entries that run DeskShardling.exe with --hook are ever added or
/// removed; every other setting and hook is left as it was.
/// </summary>
internal static class ClaudeHooks
{
    private static readonly string[] Events =
        { "PreToolUse", "SubagentStart", "SubagentStop", "UserPromptSubmit", "Stop", "StopFailure", "Notification" };

    /// <summary>Claude Code's config folder: CLAUDE_CONFIG_DIR when set (as Claude Code itself reads it), else ~/.claude.</summary>
    internal static string ClaudeDir =>
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
    private static string FilePath => Path.Combine(ClaudeDir, "settings.json");

    /// <summary>Whether Claude Code looks installed for this user (it keeps a ~/.claude folder).</summary>
    public static bool Available => Directory.Exists(ClaudeDir);

    private static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The exe our hooks run, or null when none are installed (or the file can't be read).</summary>
    public static string? InstalledPath()
    {
        if (Load() is not { } root || root["hooks"] is not JsonObject hooks) return null;
        foreach (var (_, groups) in hooks)
            foreach (var hook in Hooks(groups))
                if (IsOurs(hook)) return (string?)hook!["command"];
        return null;
    }

    /// <summary>Our hooks are installed but miss an event this version listens to (added in a later version).</summary>
    public static bool Incomplete()
    {
        if (Load() is not { } root || root["hooks"] is not JsonObject hooks) return false;
        bool any = false, missing = false;
        foreach (var ev in Events)
        {
            if (Hooks(hooks[ev]).Any(IsOurs)) any = true;
            else missing = true;
        }
        return any && missing;
    }

    /// <summary>Add (or repoint) our hooks to run <paramref name="exe"/>. False if the settings couldn't be read or written.</summary>
    public static bool Install(string exe)
    {
        var root = File.Exists(FilePath) ? Load() : new JsonObject();
        if (root == null) return false;                 // unreadable: never overwrite what we can't parse
        RemoveOurs(root);
        var hooks = root["hooks"] as JsonObject ?? new JsonObject();
        root["hooks"] = hooks;
        foreach (var ev in Events)
        {
            var groups = hooks[ev] as JsonArray ?? new JsonArray();
            hooks[ev] = groups;
            groups.Add(new JsonObject
            {
                ["hooks"] = new JsonArray(new JsonObject
                {
                    ["type"] = "command",
                    ["command"] = exe,
                    ["args"] = new JsonArray("--hook"),
                    ["async"] = true,
                    ["timeout"] = 5,
                }),
            });
        }
        return Save(root);
    }

    /// <summary>Take our hooks out again. False if the settings couldn't be read or written.</summary>
    public static bool Uninstall()
    {
        if (!File.Exists(FilePath)) return true;
        if (Load() is not { } root) return false;
        return !RemoveOurs(root) || Save(root);
    }

    /// <summary>Drop our hook entries, then any group, event or hooks object they leave empty. True if anything changed.</summary>
    private static bool RemoveOurs(JsonObject root)
    {
        if (root["hooks"] is not JsonObject hooks) return false;
        bool changed = false;
        foreach (var ev in hooks.Select(kv => kv.Key).ToList())
        {
            if (hooks[ev] is not JsonArray groups) continue;
            for (int g = groups.Count - 1; g >= 0; g--)
            {
                if (groups[g]?["hooks"] is not JsonArray list) continue;
                for (int h = list.Count - 1; h >= 0; h--)
                    if (IsOurs(list[h])) { list.RemoveAt(h); changed = true; }
                if (list.Count == 0) groups.RemoveAt(g);
            }
            if (groups.Count == 0) hooks.Remove(ev);
        }
        if (hooks.Count == 0) root.Remove("hooks");
        return changed;
    }

    private static IEnumerable<JsonNode?> Hooks(JsonNode? groups) =>
        groups is JsonArray a
            ? a.SelectMany(g => g?["hooks"] is JsonArray list ? list : Enumerable.Empty<JsonNode?>())
            : Enumerable.Empty<JsonNode?>();

    /// <summary>A hook that runs DeskShardling.exe with --hook, wherever the exe is.</summary>
    private static bool IsOurs(JsonNode? hook)
    {
        if (hook is not JsonObject o || o["command"] is not JsonValue cmd || !cmd.TryGetValue(out string? command)) return false;
        bool hookArg = o["args"] is JsonArray args && args.Any(a => a is JsonValue v && v.TryGetValue(out string? s) && s == "--hook");
        return hookArg && Path.GetFileName(command.Trim('"')).Equals("DeskShardling.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static JsonObject? Load()
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(FilePath), documentOptions: ReadOptions) as JsonObject;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Write through a temporary file, so Claude Code never reads a half-written settings file.</summary>
    private static bool Save(JsonObject root)
    {
        try
        {
            Directory.CreateDirectory(ClaudeDir);
            string tmp = FilePath + ".deskshardling.tmp";
            File.WriteAllText(tmp, root.ToJsonString(WriteOptions));
            File.Move(tmp, FilePath, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
