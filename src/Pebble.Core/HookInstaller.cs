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
        hs.OfType<JsonObject>().Any(h => (h["command"]?.GetValue<string>() ?? "").Contains(Marker, StringComparison.OrdinalIgnoreCase));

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

    public static void Uninstall(string settingsPath) => Edit(settingsPath, hooks =>
    {
        foreach (var (ev, node) in hooks.ToList())
        {
            if (node is not JsonArray list) continue;
            var kept = new JsonArray(list.Where(g => !IsOurs(g)).Select(g => g?.DeepClone()).ToArray());
            if (kept.Count == 0) hooks.Remove(ev); else hooks[ev] = kept;
        }
    });

    static JsonObject? Read(string path)
    {
        if (!File.Exists(path)) return null;
        try { return JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject; }
        catch (JsonException) { return null; }
    }

    static void Edit(string path, Action<JsonObject> change)
    {
        JsonObject root;
        if (File.Exists(path))
        {
            root = Read(path) ?? throw new InvalidOperationException($"{path} 不是有效的 JSON，Pebble 不會動它。");
            var backup = path + ".before-pebble";
            if (!File.Exists(backup)) File.Copy(path, backup);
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
