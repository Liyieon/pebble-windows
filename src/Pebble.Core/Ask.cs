using System.Text.Json.Nodes;

namespace Pebble.Core;

public enum AskKind { Permission, Question, Plan }

public sealed record Question(string Text, string Header, IReadOnlyList<string> Options, bool MultiSelect)
{
    /// <summary>Each option's description, in the same order as Options ("" when it has none).</summary>
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>What the agent is asking for, put in words for the pill. Ported from Perch's Ask.</summary>
public sealed record Ask(string Id, string Agent, string Tool, AskKind Kind, string Title, string Subject,
                         IReadOnlyList<Question> Questions, string InputJson, bool ViaPreToolUse)
{
    /// <summary>Pebble can answer it (the hook is held open waiting for us).</summary>
    public bool Answerable { get; init; } = true;
    public string? Helper { get; init; }

    public static Ask From(string id, string agent, string tool, JsonObject input, bool viaPreToolUse)
    {
        var questions = new List<Question>();
        if (tool == "AskUserQuestion" && input["questions"] is JsonArray qs)
        {
            foreach (var q in qs.OfType<JsonObject>())
            {
                var items = (q["options"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                    .Select(x => (label: Str(x["label"]), note: Str(x["description"]))).Where(x => x.label != "").ToList();
                questions.Add(new Question(Str(q["question"]), Str(q["header"]), items.Select(x => x.label).ToList(),
                    q["multiSelect"] is JsonValue m && m.TryGetValue<bool>(out var multi) && multi)
                    { Notes = items.Select(x => x.note).ToList() });
            }
        }
        var kind = tool == "AskUserQuestion" ? AskKind.Question : tool == "ExitPlanMode" ? AskKind.Plan : AskKind.Permission;
        var (verb, subject) = Describe(tool, input);
        var name = agent == "claude" ? "Claude" : agent;
        var title = kind switch
        {
            AskKind.Question => $"{name} 有問題問你",
            AskKind.Plan => $"{name} 想照計畫進行",
            _ => $"{name} 想要{verb}",
        };
        if (kind == AskKind.Question && questions.Count > 0) subject = questions[0].Text;
        return new Ask(id, agent, tool, kind, title, subject, questions, input.ToJsonString(), viaPreToolUse);
    }

    static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    /// <summary>The action and its subject: "執行指令" / the command.</summary>
    public static (string Verb, string Subject) Describe(string tool, JsonObject input)
    {
        string S(string k) => input[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        string File() => FileName(S("file_path") is { Length: > 0 } f ? f : S("notebook_path"));
        return tool switch
        {
            "Bash" or "PowerShell" => ("執行指令", Clip(S("command"), 200)),
            "Edit" or "MultiEdit" or "NotebookEdit" => ("修改檔案", File()),
            "Write" => ("寫入檔案", File()),
            "Read" => ("讀取檔案", File()),
            "WebFetch" => ("讀取網頁", Uri.TryCreate(S("url"), UriKind.Absolute, out var u) ? u.Host : S("url")),
            "WebSearch" => ("搜尋網路", $"「{Clip(S("query"), 100)}」"),
            "ExitPlanMode" => ("照計畫進行", Clip(S("plan"), 200)),
            _ when tool.StartsWith("mcp__") => McpTool(tool),
            _ => ($"使用 {tool}", Clip(S("description"), 140)),
        };
    }

    static (string, string) McpTool(string tool)
    {
        var parts = tool.Split('_', StringSplitOptions.RemoveEmptyEntries);
        var name = parts.Length > 0 ? parts[^1] : tool;
        var server = parts.Length > 2 ? parts[1] : "";
        return ($"使用 {name}", server == "" ? "" : $"來自 {server}");
    }

    /// <summary>The last part of a path, whether it uses \ or /.</summary>
    public static string FileName(string path) => path[(path.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];

    public static string Clip(string s, int max)
    {
        s = s.ReplaceLineEndings(" ").Trim();
        return s.Length <= max ? s : s[..(max - 1)] + "…";
    }

    /// <summary>The hook reply. choice: "allow", "deny", "pass" (no decision: the app shows its own prompt again), or for a
    /// single question an option label.</summary>
    public string Reply(string choice)
    {
        if (choice == "pass") return "";
        if (Kind == AskKind.Question && Questions.Count > 0 && choice != "deny")
            return ReplyAnswers(new Dictionary<string, string> { [Questions[0].Text] = choice });
        JsonObject decision = choice == "allow"
            ? new JsonObject { ["behavior"] = "allow" }
            : new JsonObject { ["behavior"] = "deny", ["message"] = "The user said no from Pebble." };
        return new JsonObject
        {
            ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PermissionRequest", ["decision"] = decision },
        }.ToJsonString();
    }

    /// <summary>The reply that answers a question: each question's text to the chosen label.</summary>
    public string ReplyAnswers(IDictionary<string, string> answers)
    {
        var input = JsonNode.Parse(InputJson) as JsonObject ?? new JsonObject();
        var a = new JsonObject();
        foreach (var (k, v) in answers) a[k] = v;
        input["answers"] = a;
        JsonObject inner = ViaPreToolUse
            ? new JsonObject { ["hookEventName"] = "PreToolUse", ["permissionDecision"] = "allow", ["updatedInput"] = input }
            : new JsonObject
            {
                ["hookEventName"] = "PermissionRequest",
                ["decision"] = new JsonObject { ["behavior"] = "allow", ["updatedInput"] = input },
            };
        return new JsonObject { ["hookSpecificOutput"] = inner }.ToJsonString();
    }
}
