using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Pebble.Core;
using Xunit;

public class HookEventTests
{
    static readonly DateTimeOffset T = DateTimeOffset.Parse("2026-12-08T10:00:00Z");

    [Fact]
    public void PermissionRequestBecomesAnAsk()
    {
        var e = HookEvent.Parse("claude", "PermissionRequest",
            """{"session_id":"s1","tool_name":"Bash","tool_input":{"command":"npm test"},"cwd":"C:\\code\\app"}""", "r1", T);
        Assert.NotNull(e);
        Assert.Equal(HookKind.Asks, e!.Kind);
        Assert.Equal("npm test", e.Ask!.Subject);
        Assert.Equal(AskKind.Permission, e.Ask.Kind);
        Assert.Equal(@"C:\code\app", e.Cwd);
    }

    [Fact]
    public void UnknownEventsAndBadJsonAreIgnored()
    {
        Assert.Null(HookEvent.Parse("claude", "Whatever", """{"session_id":"s1"}""", "r", T));
        Assert.Null(HookEvent.Parse("claude", "Stop", "not json", "r", T));
        Assert.Null(HookEvent.Parse("claude", "Stop", """{"x":1}""", "r", T));
        // PreToolUse counts only for a question.
        Assert.Null(HookEvent.Parse("claude", "PreToolUse", """{"session_id":"s1","tool_name":"Bash"}""", "r", T));
    }

    [Fact]
    public void AllowAndDenyReplies()
    {
        var a = HookEvent.Parse("claude", "PermissionRequest", """{"session_id":"s","tool_name":"Write","tool_input":{"file_path":"C:\\a\\b.txt"}}""", "r", T)!.Ask!;
        var allow = JsonNode.Parse(a.Reply("allow"))!;
        Assert.Equal("allow", allow["hookSpecificOutput"]!["decision"]!["behavior"]!.GetValue<string>());
        Assert.Equal("PermissionRequest", allow["hookSpecificOutput"]!["hookEventName"]!.GetValue<string>());
        var deny = JsonNode.Parse(a.Reply("deny"))!;
        Assert.Equal("deny", deny["hookSpecificOutput"]!["decision"]!["behavior"]!.GetValue<string>());
        Assert.Equal("b.txt", a.Subject);
    }

    [Fact]
    public void QuestionAnswerGoesIntoUpdatedInput()
    {
        var body = """{"session_id":"s","tool_name":"AskUserQuestion","tool_input":{"questions":[{"question":"Which DB?","header":"DB","multiSelect":false,"options":[{"label":"Postgres"},{"label":"SQLite"}]}]}}""";
        var viaPermission = HookEvent.Parse("claude", "PermissionRequest", body, "r", T)!.Ask!;
        Assert.Equal(AskKind.Question, viaPermission.Kind);
        Assert.Equal(new[] { "Postgres", "SQLite" }, viaPermission.Questions[0].Options);
        var r = JsonNode.Parse(viaPermission.Reply("SQLite"))!["hookSpecificOutput"]!;
        Assert.Equal("SQLite", r["decision"]!["updatedInput"]!["answers"]!["Which DB?"]!.GetValue<string>());

        var viaPre = HookEvent.Parse("claude", "PreToolUse", body, "r", T)!.Ask!;
        var p = JsonNode.Parse(viaPre.Reply("Postgres"))!["hookSpecificOutput"]!;
        Assert.Equal("PreToolUse", p["hookEventName"]!.GetValue<string>());
        Assert.Equal("allow", p["permissionDecision"]!.GetValue<string>());
        Assert.Equal("Postgres", p["updatedInput"]!["answers"]!["Which DB?"]!.GetValue<string>());
    }

    [Fact]
    public void SeveralQuestionsWithNotesAndHandBack()
    {
        var body = """{"session_id":"s","tool_name":"AskUserQuestion","tool_input":{"questions":[{"question":"Which DB?","header":"DB","multiSelect":false,"options":[{"label":"Postgres","description":"full"},{"label":"SQLite"}]},{"question":"Features?","header":"F","multiSelect":true,"options":[{"label":"Login"},{"label":"Search"}]}]}}""";
        var a = HookEvent.Parse("claude", "PermissionRequest", body, "r", T)!.Ask!;
        Assert.Equal(2, a.Questions.Count);
        Assert.Equal(new[] { "full", "" }, a.Questions[0].Notes);
        Assert.True(a.Questions[1].MultiSelect);
        var r = JsonNode.Parse(a.ReplyAnswers(new Dictionary<string, string> { ["Which DB?"] = "SQLite", ["Features?"] = "Login, Search" }))!;
        var answers = r["hookSpecificOutput"]!["decision"]!["updatedInput"]!["answers"]!;
        Assert.Equal("Login, Search", answers["Features?"]!.GetValue<string>());
        Assert.Equal("", a.Reply("pass"));
    }
}

public class LiveTests
{
    static HookEvent Ev(string ev, string body, int sec) =>
        HookEvent.Parse("claude", ev, body, Guid.NewGuid().ToString(), DateTimeOffset.Parse("2026-12-08T10:00:00Z").AddSeconds(sec))!;

    [Fact]
    public void ToolRunSettlesTheAsk()
    {
        var l = new Live();
        Assert.False(l.Apply(Ev("UserPromptSubmit", """{"session_id":"s"}""", 0)));
        Assert.True(l.Apply(Ev("PermissionRequest", """{"session_id":"s","tool_name":"Bash"}""", 1)));
        Assert.Equal(Status.Asking, l.Kind);
        l.Apply(Ev("PostToolUse", """{"session_id":"s","tool_name":"Bash"}""", 2));
        Assert.Equal(Status.Working, l.Kind);
        Assert.Empty(l.Asks);
        Assert.True(l.Apply(Ev("Stop", """{"session_id":"s","last_assistant_message":"All done"}""", 3)));
        Assert.Equal(Status.Finished, l.Kind);
        Assert.Equal("All done", l.Message);
    }

    [Fact]
    public void AHelpersToolDoesNotSettleTheSessionsQuestion()
    {
        var l = new Live();
        l.Apply(Ev("PermissionRequest", """{"session_id":"s","tool_name":"AskUserQuestion","tool_input":{}}""", 1));
        l.Apply(Ev("PostToolUse", """{"session_id":"s","agent_id":"helper1","tool_name":"Read"}""", 2));
        Assert.Equal(Status.Asking, l.Kind);
        Assert.False(l.Apply(Ev("Stop", """{"session_id":"s","agent_id":"helper1"}""", 3)));
        Assert.Equal(Status.Asking, l.Kind);
    }
}

public class TranscriptTests
{
    static string L(string json) => json;

    [Fact]
    public void ReadsTitleCwdAndLastMessages()
    {
        var lines = new[]
        {
            L("""{"type":"user","sessionId":"abc","cwd":"C:\\code\\shop","gitBranch":"main","timestamp":"2026-12-08T09:00:00Z","message":{"role":"user","content":"<system-reminder>x</system-reminder>Fix the cart total"}}"""),
            L("""{"type":"assistant","timestamp":"2026-12-08T09:00:05Z","message":{"role":"assistant","stop_reason":"tool_use","content":[{"type":"text","text":"Looking."},{"type":"tool_use","id":"t1","name":"Read","input":{"file_path":"C:\\code\\shop\\cart.ts"}}]}}"""),
            L("""{"type":"user","timestamp":"2026-12-08T09:00:06Z","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1","content":"..."}]}}"""),
            L("""{"type":"assistant","timestamp":"2026-12-08T09:01:00Z","message":{"role":"assistant","stop_reason":"end_turn","content":[{"type":"text","text":"Fixed: rounding was off."}]}}"""),
            L("""{"type":"ai-title","aiTitle":"Fix cart total"}"""),
            "garbage line",
        };
        var d = Transcript.Parse(lines);
        Assert.Equal("abc", d.SessionId);
        Assert.Equal(@"C:\code\shop", d.Cwd);
        Assert.Equal("main", d.Branch);
        Assert.Equal("Fix cart total", d.Title);
        Assert.Equal("Fix the cart total", d.LastUserText);
        Assert.Equal("Fixed: rounding was off.", d.LastAssistantText);
        Assert.False(d.TurnOpen);
        Assert.Null(d.PendingTool);
    }

    [Fact]
    public void OpenToolCallAndInterrupt()
    {
        var open = Transcript.Parse(new[]
        {
            """{"type":"user","message":{"content":"run it"}}""",
            """{"type":"assistant","message":{"stop_reason":"tool_use","content":[{"type":"tool_use","id":"t1","name":"Bash","input":{"command":"npm test"}}]}}""",
        });
        Assert.True(open.TurnOpen);
        Assert.Equal("Bash", open.PendingTool);
        Assert.Equal("執行 npm test", open.Step);

        var stopped = Transcript.Parse(new[]
        {
            """{"type":"user","message":{"content":"run it"}}""",
            """{"type":"user","message":{"content":[{"type":"text","text":"[Request interrupted by user]"}]}}""",
        });
        Assert.False(stopped.TurnOpen);
        Assert.True(stopped.Interrupted);
    }

    [Fact]
    public void StatusFromTranscriptAndHooks()
    {
        var now = DateTimeOffset.Parse("2026-12-08T10:00:00Z");
        var d = new Digest { TurnOpen = true, LastRole = "user", LastTimestamp = now.AddMinutes(-2) };
        Assert.Equal(Status.Working, SessionScanner.Build("s", d, now.AddMinutes(-2), null, null, now).Status);
        d.LastTimestamp = now.AddHours(-2);
        Assert.Equal(Status.Stopped, SessionScanner.Build("s", d, now.AddHours(-2), null, null, now).Status);

        var live = new Live { Kind = Status.Asking, At = now.AddMinutes(-1) };
        Assert.Equal(Status.Asking, SessionScanner.Build("s", d, now.AddHours(-2), live, null, now).Status);
        // Esc sends no hook: a later interrupt in the transcript wins.
        var esc = new Digest { Interrupted = true, LastRole = "user", LastTimestamp = now };
        Assert.Equal(Status.Stopped, SessionScanner.Build("s", esc, now, live, null, now).Status);
    }
}

public class HookInstallerTests
{
    [Fact]
    public void InstallKeepsOtherHooksAndUninstallRemovesOnlyOurs()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "settings.json");
        File.WriteAllText(path, """
        {
          "model": "opus",
          "hooks": { "Stop": [ { "hooks": [ { "type": "command", "command": "say done" } ] } ] }
        }
        """);
        HookInstaller.Install(path, @"C:\Program Files\Pebble\pebble-hook.exe");
        Assert.True(HookInstaller.IsInstalled(path));
        Assert.True(File.Exists(path + ".before-pebble"));
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("opus", root["model"]!.GetValue<string>());
        Assert.Equal(2, root["hooks"]!["Stop"]!.AsArray().Count);
        var cmd = root["hooks"]!["PermissionRequest"]![0]!["hooks"]![0]!["command"]!.GetValue<string>();
        Assert.Equal("\"C:/Program Files/Pebble/pebble-hook.exe\" claude PermissionRequest", cmd);

        HookInstaller.Install(path, @"C:\x\pebble-hook.exe");   // again: no duplicates
        Assert.Equal(2, JsonNode.Parse(File.ReadAllText(path))!["hooks"]!["Stop"]!.AsArray().Count);

        HookInstaller.Uninstall(path);
        Assert.False(HookInstaller.IsInstalled(path));
        var after = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Single(after["hooks"]!["Stop"]!.AsArray());
        Assert.Null(after["hooks"]!["PermissionRequest"]);
    }
}

public class SafetyTests
{
    [Fact]
    public void AFileWithCommentsIsNeverRewritten()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "settings.json");
        var text = "{\n  // mine\n  \"model\": \"opus\"\n}";
        File.WriteAllText(path, text);
        Assert.Throws<InvalidOperationException>(() => HookInstaller.Install(path, @"C:\x\pebble-hook.exe"));
        Assert.Equal(text, File.ReadAllText(path));
        Assert.False(File.Exists(path + ".before-pebble"));
    }

    [Fact]
    public void UninstallKeepsSomeoneElsesCommandInTheSameGroup()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "settings.json");
        File.WriteAllText(path, """{"hooks":{"Stop":[{"hooks":[{"type":"command","command":"notify.exe"},{"type":"command","command":"\"C:/p/pebble-hook.exe\" claude Stop"}]}]}}""");
        HookInstaller.Uninstall(path);
        var stop = JsonNode.Parse(File.ReadAllText(path))!["hooks"]!["Stop"]!.AsArray();
        Assert.Single(stop);
        Assert.Equal("notify.exe", stop[0]!["hooks"]![0]!["command"]!.GetValue<string>());
        Assert.Single(stop[0]!["hooks"]!.AsArray());
        Assert.True(File.Exists(path + ".pebble-previous"));
    }

    [Fact]
    public void OnlyPlainIdsAreLaunched()
    {
        Assert.True(SessionScanner.IsSafeId("0b6f3c1e-8f2a-4c55-9d1e-123456789abc"));
        Assert.False(SessionScanner.IsSafeId("abc & del C:\\x"));
        Assert.False(SessionScanner.IsSafeId("abc; calc"));
        Assert.False(SessionScanner.IsSafeId(""));
        Assert.False(SessionScanner.IsSafeId(null));
    }
}

public class HookServerTests
{
    [Fact]
    public async Task HoldsADesktopAskUntilAnswered()
    {
        using var server = new HookServer { Alongside = id => id == "desk" };
        var info = server.Start();
        HookEvent? seen = null;
        var got = new TaskCompletionSource();
        server.OnEvent += e => { seen = e; got.TrySetResult(); };

        using var http = new HttpClient();
        var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{info.Port}/claude/PermissionRequest")
        { Content = new StringContent("""{"session_id":"desk","tool_name":"Bash","tool_input":{"command":"ls"}}""", Encoding.UTF8, "application/json") };
        req.Headers.Add("X-Pebble-Token", info.Token);
        var pending = http.SendAsync(req);
        await got.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(pending.IsCompleted);
        Assert.True(seen!.Ask!.Answerable);
        Assert.True(server.Answer(seen.Ask.Id, seen.Ask.Reply("allow")));
        var res = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("\"allow\"", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TerminalAskIsAnsweredAtOnceAndWrongTokenRefused()
    {
        using var server = new HookServer();
        var info = server.Start();
        HookEvent? seen = null;
        server.OnEvent += e => seen = e;
        using var http = new HttpClient();

        var bad = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{info.Port}/claude/Stop") { Content = new StringContent("""{"session_id":"x"}""") };
        bad.Headers.Add("X-Pebble-Token", "nope");
        Assert.Equal(403, (int)(await http.SendAsync(bad)).StatusCode);

        var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{info.Port}/claude/PermissionRequest")
        { Content = new StringContent("""{"session_id":"term","tool_name":"Bash","tool_input":{"command":"ls"}}""") };
        req.Headers.Add("X-Pebble-Token", info.Token);
        var res = await http.SendAsync(req).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("", await res.Content.ReadAsStringAsync());
        await Task.Delay(50);
        Assert.False(seen!.Ask!.Answerable);
    }
}
