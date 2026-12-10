using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pebble.Core;

/// <summary>Adds Pebble's entries to ~/.claude/settings.json and takes them out again. Ported from Perch's HookInstaller.
/// The first edit backs the file up as settings.json.before-pebble.</summary>
public static class HookInstaller
{
    public const string Marker = "pebble-hook";

    public sealed record Hook(string Event, string? Matcher, bool Async, int Timeout);

    public static readonly Hook[] ClaudeHooks =
    {
        new("UserPromptSubmit", null, true, 10),
        new("PostToolUse", "*", true, 10),
        new("Stop", null, true, 10),
        new("StopFailure", null, true, 10),
        new("PermissionRequest", "*", false, 3600),
        new("PreToolUse", "AskUserQuestion", false, 3600),
    };

    /// <summary>The command line for one event. Forward slashes, so it reads the same in cmd and in Git Bash
    /// (GUESS: which shell Claude Code uses for hooks on Windows depends on the install).</summary>
    public static string Command(string hookExe, string ev) => $"\"{hookExe.Replace('\\', '/')}\" claude {ev}";

    public static bool IsOurs(JsonNode? group) =>
        group is JsonObject g && g["hooks"] is JsonArray hs &&
        hs.Any(IsOurCommand);

    public static bool IsInstalled(string settingsPath)
    {
        var hooks = Read(settingsPath)?["hooks"] as JsonObject;
        return hooks is not null && ClaudeHooks.All(h => (hooks[h.Event] as JsonArray)?.Any(IsOurs) == true);
    }

    public static void Install(string settingsPath, string hookExe) => Edit(settingsPath, hooks =>
    {
        foreach (var h in ClaudeHooks)
        {
            var list = hooks[h.Event] as JsonArray ?? new JsonArray();
            var kept = new JsonArray(list.Where(g => !IsOurs(g)).Select(g => g?.DeepClone()).ToArray());
            var handler = new JsonObject { ["type"] = "command", ["command"] = Command(hookExe, h.Event), ["timeout"] = h.Timeout };
            if (h.Async) handler["async"] = true;
            var group = new JsonObject { ["hooks"] = new JsonArray(handler) };
            if (h.Matcher is not null) group["matcher"] = h.Matcher;
            kept.Add(group);
            hooks[h.Event] = kept;
        }
    });

    /// <summary>Takes out only Pebble's own commands. Anyone else's hooks, even in the same group, stay as they were.</summary>
    public static void Uninstall(string settingsPath) => Edit(settingsPath, hooks =>
    {
        foreach (var (ev, node) in hooks.ToList())
        {
            if (node is not JsonArray list) continue;
            var kept = new JsonArray();
            foreach (var g in list)
            {
                if (!IsOurs(g)) { kept.Add(g?.DeepClone()); continue; }
                var group = (JsonObject)g!.DeepClone();
                var handlers = new JsonArray(((JsonArray)group["hooks"]!).Where(h => !IsOurCommand(h)).Select(h => h?.DeepClone()).ToArray());
                if (handlers.Count == 0) continue;
                group["hooks"] = handlers;
                kept.Add(group);
            }
            if (kept.Count == 0) hooks.Remove(ev); else hooks[ev] = kept;
        }
    });

    static bool IsOurCommand(JsonNode? h) =>
        h is JsonObject o && (o["command"] is JsonValue v && v.TryGetValue<string>(out var c) ? c : "").Contains(Marker, StringComparison.OrdinalIgnoreCase);

    /// <summary>Strict JSON only. A file with comments would lose them when written back, so it is read but never edited.</summary>
    static JsonObject? Read(string path)
    {
        if (!File.Exists(path)) return null;
        try { return JsonNode.Parse(File.ReadAllText(path)) as JsonObject; }
        catch (JsonException) { return null; }
    }

    static void Edit(string path, Action<JsonObject> change)
    {
        JsonObject root;
        if (File.Exists(path))
        {
            root = Read(path) ?? throw new InvalidOperationException(
                $"{path} 不是標準 JSON（可能有註解或格式錯誤），Pebble 不會修改它。請手動加入 hooks，或先整理這個檔案。");
            // The first backup is kept for good (the file as it was before Pebble ever touched it);
            // every edit also leaves the version just before it.
            var first = path + ".before-pebble";
            if (!File.Exists(first)) File.Copy(path, first);
            File.Copy(path, path + ".pebble-previous", overwrite: true);
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            root = new JsonObject();
        }
        var hooks = root["hooks"] as JsonObject ?? new JsonObject();
        change(hooks);
        if (hooks.Count == 0) root.Remove("hooks"); else root["hooks"] = hooks;
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, path, overwrite: true);
    }
}
