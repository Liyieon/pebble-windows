using System.Text.Json;
using System.Text.Json.Nodes;
using static Pebble.Core.Transcript;

namespace Pebble.Core;

/// <summary>What a Claude Code transcript (.jsonl) says, latest fact wins. A small port of Perch's TranscriptParser.</summary>
public sealed class Digest
{
    public string? SessionId, Cwd, Branch, Title, Entrypoint;
    public string? LastUserText, LastAssistantText, LastRole, Step;
    public DateTimeOffset? LastTimestamp;
    public bool TurnOpen, Interrupted;
    /// <summary>The tool call still waiting for its result when the file ends, if the turn is open.</summary>
    public string? PendingTool;
    /// <summary>The model of the last answer, and how many tokens of conversation it was given. Null right after /compact.</summary>
    public string? Model;
    public long? ContextTokens;
}

/// <summary>Takes a transcript line by line and keeps its digest up to date.</summary>
public sealed class TranscriptParser
{
    readonly Digest d = new();
    readonly List<(string Id, string Name)> open = new();

    public Digest Digest
    {
        get { d.PendingTool = d.TurnOpen && open.Count > 0 ? open[^1].Name : null; return d; }
    }

    /// <summary>False when the line is not a whole JSON object.</summary>
    public bool Add(string line)
    {
        JsonObject? o;
        try { o = JsonNode.Parse(line) as JsonObject; } catch (JsonException) { return false; }
        if (o is null) return false;
        var type = S(o, "type");
        if (type == "custom-title" && S(o, "customTitle") is { Length: > 0 } ct) d.Title = ct;
        else if (type == "ai-title" && S(o, "aiTitle") is { Length: > 0 } at && d.Title is null) d.Title = at;
        else if (type == "summary" && S(o, "summary") is { Length: > 0 } sm && d.Title is null) d.Title = sm;
        if (B(o, "isSidechain")) return true;
        if (S(o, "sessionId") is { } sid) d.SessionId = sid;
        if (S(o, "cwd") is { } cwd) d.Cwd = cwd;
        if (S(o, "gitBranch") is { Length: > 0 } br && br != "HEAD") d.Branch = br;
        if (S(o, "entrypoint") is { } ep) d.Entrypoint = ep;
        if (type == "system" && S(o, "subtype") == "compact_boundary") d.ContextTokens = null;
        if ((type != "user" && type != "assistant") || B(o, "isMeta")) return true;

        if (B(o, "isCompactSummary")) return true;   // written by Claude Code when it shortens the conversation, not by you

        var message = o["message"] as JsonObject;
        var content = message?["content"];
        var blocks = (content as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        if (type == "assistant")
        {
            // Messages Claude Code makes up itself ("<synthetic>") count nothing.
            if (message?["usage"] is JsonObject u && N(u, "input_tokens") + N(u, "cache_read_input_tokens") + N(u, "cache_creation_input_tokens") is > 0 and var given)
            { d.ContextTokens = given; d.Model = S(message, "model"); }
            var stop = message is null ? null : S(message, "stop_reason");
            d.TurnOpen = stop is not ("end_turn" or "stop_sequence" or "max_tokens" or "refusal");
            foreach (var b in blocks.Where(b => S(b, "type") == "tool_use"))
            {
                var name = S(b, "name") ?? "";
                open.Add((S(b, "id") ?? "", name));
                var step = Activity(name, b["input"] as JsonObject ?? new JsonObject());
                if (step is not null) d.Step = step;
            }
        }
        else if (IsInterrupt(content))
        {
            d.TurnOpen = false; d.Interrupted = true; open.Clear();
            if (S(o, "timestamp") is { } its && DateTimeOffset.TryParse(its, out var iw)) d.LastTimestamp = iw;
            return true;
        }
        else
        {
            d.TurnOpen = true;
            var answered = blocks.Where(b => S(b, "type") == "tool_result").Select(b => S(b, "tool_use_id")).ToHashSet();
            open.RemoveAll(x => answered.Contains(x.Id));
        }
        if (!d.TurnOpen) open.Clear();

        var text = Text(content);
        if (string.IsNullOrEmpty(text)) return true;
        if (S(o, "timestamp") is { } ts && DateTimeOffset.TryParse(ts, out var when)) d.LastTimestamp = when;
        if (type == "user") { d.LastUserText = text; d.Step = null; }
        else d.LastAssistantText = text;
        d.Interrupted = false;
        d.LastRole = type;
        return true;
    }
}

public static class Transcript
{
    public static Digest Parse(IEnumerable<string> lines)
    {
        var p = new TranscriptParser();
        foreach (var line in lines) p.Add(line);
        return p.Digest;
    }

    public static bool IsInterrupt(JsonNode? content) => content switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s.StartsWith("[Request interrupted"),
        JsonArray a => a.OfType<JsonObject>().Any(b => S(b, "text")?.StartsWith("[Request interrupted") == true),
        _ => false,
    };

    /// <summary>Plain text of a message on one line, without injected reminders or command wrappers.</summary>
    public static string? Text(JsonNode? content)
    {
        string raw = content switch
        {
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            JsonArray a => string.Join(" ", a.OfType<JsonObject>().Where(b => S(b, "type") == "text").Select(b => S(b, "text") ?? "")),
            _ => "",
        };
        foreach (var tag in new[] { "system-reminder", "command-name", "command-message", "command-args", "local-command-stdout" })
            raw = Strip(raw, $"<{tag}>", $"</{tag}>");
        raw = string.Join(" ", raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return raw.Length == 0 ? null : raw;
    }

    static string Strip(string s, string open, string close)
    {
        while (true)
        {
            var i = s.IndexOf(open, StringComparison.Ordinal);
            if (i < 0) return s;
            var j = s.IndexOf(close, i, StringComparison.Ordinal);
            s = j < 0 ? s[..i] : s[..i] + s[(j + close.Length)..];
        }
    }

    /// <summary>What a tool call is doing, in a few words.</summary>
    public static string? Activity(string tool, JsonObject input)
    {
        string In(string k) => S(input, k) ?? "";
        string File() => Ask.FileName(In("file_path"));
        return tool switch
        {
            "Bash" or "PowerShell" => "執行 " + Ask.Clip(In("description") is { Length: > 0 } dsc ? dsc : In("command"), 60),
            "Read" => $"讀取 {File()}",
            "Edit" or "MultiEdit" => $"修改 {File()}",
            "Write" => $"寫入 {File()}",
            "Grep" => $"搜尋「{Ask.Clip(In("pattern"), 40)}」",
            "Glob" => $"尋找「{Ask.Clip(In("pattern"), 40)}」",
            "WebSearch" => $"上網搜尋「{Ask.Clip(In("query"), 40)}」",
            "WebFetch" => "讀取網頁",
            "Task" or "Agent" => "助手：" + Ask.Clip(In("description"), 50),
            "TodoWrite" or "AskUserQuestion" or "ExitPlanMode" or "ToolSearch" => null,
            _ => $"使用 {tool}",
        };
    }

    internal static string? S(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    internal static long N(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue<long>(out var n) ? n : 0;
    internal static bool B(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}
