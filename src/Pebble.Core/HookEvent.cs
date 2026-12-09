using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pebble.Core;

public enum HookKind { Started, ToolRan, Asks, Finished, Failed }

/// <summary>Something Claude Code told Pebble through a hook, the moment it happened.
/// Ported from Perch's HookEvent (LiveStatus.swift), Claude only.</summary>
public sealed record HookEvent(string Agent, string SessionId, HookKind Kind, DateTimeOffset At)
{
    public string? Tool { get; init; }
    public Ask? Ask { get; init; }
    public string? Message { get; init; }
    public int? Pid { get; init; }
    public string? Cwd { get; init; }
    public string? TranscriptPath { get; init; }
    /// <summary>Set when a helper (subagent) sent it.</summary>
    public string? Helper { get; init; }

    /// <summary>Reads a hook's JSON body. Null for anything Pebble does not use.</summary>
    public static HookEvent? Parse(string agent, string ev, string body, string requestId, DateTimeOffset at, int? pid = null)
    {
        JsonObject? o;
        try { o = JsonNode.Parse(body) as JsonObject; } catch (JsonException) { return null; }
        if (o is null) return null;
        var session = Str(o, "session_id");
        if (string.IsNullOrEmpty(session)) return null;
        var helper = Str(o, "agent_id");
        if (helper == "") helper = null;
        var tool = Str(o, "tool_name") ?? "";
        var input = o["tool_input"] as JsonObject ?? new JsonObject();

        HookEvent? e = ev switch
        {
            "UserPromptSubmit" => new(agent, session, HookKind.Started, at),
            "PostToolUse" => new(agent, session, HookKind.ToolRan, at) { Tool = tool },
            "PermissionRequest" => new(agent, session, HookKind.Asks, at)
                { Ask = Ask.From(requestId, agent, tool, input, viaPreToolUse: false) with { Helper = helper } },
            // Bypass-permissions mode sends no PermissionRequest for a question, but PreToolUse still runs.
            "PreToolUse" when agent == "claude" && tool == "AskUserQuestion" => new(agent, session, HookKind.Asks, at)
                { Ask = Ask.From(requestId, agent, tool, input, viaPreToolUse: true) with { Helper = helper } },
            "Stop" => new(agent, session, HookKind.Finished, at) { Message = Str(o, "last_assistant_message") },
            "StopFailure" => new(agent, session, HookKind.Failed, at),
            _ => null,
        };
        if (e is null) return null;
        return e with
        {
            Pid = pid,
            Helper = helper,
            Cwd = Str(o, "cwd"),
            TranscriptPath = Str(o, "transcript_path"),
        };
    }

    static string? Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
