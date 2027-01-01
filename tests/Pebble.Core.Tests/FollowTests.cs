using System.Text;
using Pebble.Core;
using Xunit;

public class FollowTests
{
    readonly string dir = Directory.CreateTempSubdirectory().FullName;

    static string User(string text, string more = "") => $$$"""{"type":"user",{{{more}}}"message":{"content":"{{{text}}}"}}""" + "\n";
    static string Said(string text) => $$$"""{"type":"assistant","message":{"stop_reason":"end_turn","content":[{"type":"text","text":"{{{text}}}"}]}}""" + "\n";

    [Fact]
    public void ReadsOnlyWhatWasAdded()
    {
        var path = Path.Combine(dir, "a.jsonl");
        File.WriteAllText(path, User("first") + Said(new string('x', 3_000_000)));   // a line longer than one read
        var f = new TranscriptFollower(path);
        Assert.Equal(3_000_000, f.Update().LastAssistantText!.Length);
        Assert.Equal(new FileInfo(path).Length, f.BytesRead);

        var before = f.BytesRead;
        var added = User("第二個問題");
        File.AppendAllText(path, added);
        Assert.Equal("第二個問題", f.Update().LastUserText);
        Assert.InRange(f.BytesRead - before, Encoding.UTF8.GetByteCount(added), Encoding.UTF8.GetByteCount(added) + 64);
        Assert.True(f.Update().TurnOpen);
    }

    [Fact]
    public void AHalfWrittenLineWaitsForItsRest()
    {
        var path = Path.Combine(dir, "b.jsonl");
        var line = Encoding.UTF8.GetBytes(User("問題"));
        var cut = line.Length - 8;   // inside a character
        File.WriteAllBytes(path, [.. Encoding.UTF8.GetBytes(User("old")), .. line[..cut]]);
        var f = new TranscriptFollower(path);
        Assert.Equal("old", f.Update().LastUserText);
        using (var s = new FileStream(path, FileMode.Append)) s.Write(line.AsSpan(cut));
        Assert.Equal("問題", f.Update().LastUserText);

        File.AppendAllText(path, Said("no line break").TrimEnd('\n'));
        Assert.Equal("no line break", f.Update().LastAssistantText);
        File.AppendAllText(path, "\n" + User("next"));
        Assert.Equal("next", f.Update().LastUserText);
    }

    [Fact]
    public void AReplacedFileIsReadAgain()
    {
        var path = Path.Combine(dir, "c.jsonl");
        File.WriteAllText(path, User("one", "\"cwd\":\"C:\\\\old\",") + Said("done"));
        var f = new TranscriptFollower(path);
        Assert.Equal(@"C:\old", f.Update().Cwd);
        File.WriteAllText(path, User("short"));
        Assert.Null(f.Update().Cwd);
        File.WriteAllText(path, User("other and much longer than what was there before") + Said("again"));
        var d = f.Update();
        Assert.Equal("again", d.LastAssistantText);
        Assert.StartsWith("other", d.LastUserText);
    }

    [Fact]
    public void BackgroundSessionsAreHiddenUnlessTheyAsk()
    {
        var projects = Directory.CreateDirectory(Path.Combine(dir, "projects", "p")).FullName;
        var bg = Path.Combine(projects, "bg.jsonl");
        File.WriteAllText(Path.Combine(projects, "mine.jsonl"), User("hi", "\"entrypoint\":\"cli\","));
        // Quoting the setting in a message does not make a session a background one.
        File.WriteAllText(Path.Combine(projects, "quote.jsonl"), User("""say \"entrypoint\":\"sdk-cli\" """));
        File.WriteAllText(bg, User("observe", "\"entrypoint\":\"sdk-cli\","));
        var store = new SessionStore(Path.Combine(dir, "projects"), new DesktopSessions(Path.Combine(dir, "none")));
        string[] Ids() => store.Refresh(DateTimeOffset.Now).Select(s => s.Id).Order().ToArray();
        HookEvent Ev(string ev, string id, string path) => HookEvent.Parse("claude", ev,
            $$"""{"session_id":"{{id}}","tool_name":"Bash","transcript_path":"{{path.Replace(@"\", @"\\")}}"}""", ev, DateTimeOffset.Now)!;

        Assert.Equal(["mine", "quote"], Ids());
        store.Apply(Ev("Stop", "bg", bg));
        store.Apply(Ev("Stop", "mine", Path.Combine(projects, "mine.jsonl")));
        Assert.True(store.Hides("bg"));
        Assert.False(store.Hides("mine"));
        Assert.Equal(["mine", "quote"], Ids());
        store.Apply(Ev("PermissionRequest", "bg", bg));
        Assert.False(store.Hides("bg"));
        Assert.Equal(["bg", "mine", "quote"], Ids());
        store.Settle("PermissionRequest");
        Assert.Equal(["mine", "quote"], Ids());
        store.ShowBackground = true;
        Assert.Equal(["bg", "mine", "quote"], Ids());
    }

    [Fact]
    public void AProgramInsideASessionIsBackground()
    {
        var path = Path.Combine(dir, "i.jsonl");
        File.WriteAllText(path, User("summarise", "\"entrypoint\":\"claude-desktop\",\"entrypointInherited\":true,"));
        Assert.True(SessionScanner.IsBackground(TranscriptFollower.Entrypoint(path)));
        File.WriteAllText(path, User("mine", "\"entrypoint\":\"claude-desktop\","));
        Assert.Equal("claude-desktop", TranscriptFollower.Entrypoint(path));
    }

    [Fact]
    public void AShortenedConversationKeepsWhatYouSaid()
    {
        var d = Transcript.Parse([User("my question"), User("This session is being continued", "\"isCompactSummary\":true,")]);
        Assert.Equal("my question", d.LastUserText);
    }

    [Fact]
    public async Task TheWatcherReportsSessionsButNotTheirHelpers()
    {
        var root = Path.Combine(dir, "watched");
        using var w = new ChangeWatcher(root, "*.jsonl", 1);
        w.Ensure();                     // not there yet
        Assert.False(w.Take());
        var helpers = Directory.CreateDirectory(Path.Combine(root, "p", "s", "subagents")).FullName;
        w.Ensure();
        Assert.True(w.Take());          // just started: look once
        await Task.Delay(200);
        w.Take();

        File.WriteAllText(Path.Combine(helpers, "h.jsonl"), "{}\n");
        await Task.Delay(300);
        Assert.False(w.Take());
        File.AppendAllText(Path.Combine(root, "p", "s.jsonl"), "{}\n");
        var saw = false;
        for (var i = 0; i < 50 && !saw; i++) { await Task.Delay(100); saw = w.Take(); }
        Assert.True(saw);
    }
}
