using System.Text.Json;
using PebbleCursor.Core;
using Xunit;

public class PetTests
{
    static readonly JsonElement Trace = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "playground-trace.json"))).RootElement;
    sealed record Part(double Secs, Action<Pet, double>? Do = null);

    static readonly Dictionary<string, Part[]> Runs = new()
    {
        ["walk"] = [new(1), new(1, (p, t) => p.Move(560 + t * 450, 330)), new(1.5)],
        ["back"] = [new(.3), new(.7, (p, t) => p.Move(560 - t * 600, 330 + t * 200)), new(2)],
        ["dash"] = [new(.3), new(.35, (p, t) => p.Move(560 + t * 9000, 330)), new(2.5)],
        ["click"] = [new(1), new(0, (p, _) => p.Press(560, 330)), new(.1), new(0, (p, _) => p.Release()), new(1)],
        ["scroll"] = [new(.2), new(.3, (p, _) => p.Wheel(12)), new(1.5)],
        ["drag"] = [new(.2), new(0, (p, _) => p.Press(560, 330)), new(.8, (p, t) => p.Move(560 + t * 700, 330)), new(.6), new(0, (p, _) => p.Release()), new(1.5)],
        ["shake"] = [new(.2), new(.7, (p, t) => p.Move(560 + Math.Sin(t * 40) * 90, 330)), new(3.5)],
        ["nap"] = [new(14), new(.3, (p, t) => p.Move(560 + t * 480, 330)), new(1)],
        ["asking"] = [new(.2), new(0, (p, _) => p.SetMood(Mood.Asking)), new(2)],
        ["finished"] = [new(.2), new(0, (p, _) => p.SetMood(Mood.Finished)), new(6)],
        ["failed"] = [new(.2), new(0, (p, _) => p.SetMood(Mood.Failed)), new(1)],
        ["working"] = [new(.2), new(0, (p, _) => p.SetMood(Mood.Working)), new(3)],
    };
    public static IEnumerable<object[]> Names => Runs.Keys.Select(k => new object[] { k });

    static Pet New(double unit = 1)
    {
        var p = new Pet { Size = 100, Unit = unit, Random = () => .5 };
        p.Place(400 * unit, 400 * unit, 560 * unit, 330 * unit);
        return p;
    }

    /// <summary>The program moves exactly like the web version that was approved.</summary>
    [Theory, MemberData(nameof(Names))]
    public void MovesLikeThePlayground(string name)
    {
        var p = New(); int n = 0, row = 0; var rows = Trace.GetProperty(name);
        foreach (var part in Runs[name])
        {
            if (part.Secs == 0) { part.Do!(p, 0); continue; }
            for (var i = 0; i < (int)Math.Round(part.Secs * 120); i++)
            {
                part.Do?.Invoke(p, i / 120.0); p.Step(1 / 120.0);
                if (++n % 12 != 0) continue;
                var want = rows[row++];
                Assert.Equal(want[0].GetString(), p.State.ToString().ToLowerInvariant());
                Assert.Equal(want[1].GetString(), p.Mood.ToString().ToLowerInvariant());
                double[] got = [p.X, p.Y, p.Face, p.Rot, p.Phase, p.Walk, p.Squash, p.Z, p.Tuck, p.Sit, p.Nap, p.Lid, p.GazeX, p.GazeY, p.Pupil, .. p.AntennaAngle];
                for (var k = 0; k < got.Length; k++) Assert.True(Math.Abs(want[k + 2].GetDouble() - got[k]) < 1e-3, $"{name} row {row} value {k}: {want[k + 2]} / {got[k]}");
            }
        }
        Assert.Equal(rows.GetArrayLength(), row);
    }

    [Fact]
    public void LooksTheSameOnAScaledScreen()
    {
        Pet a = New(), b = New(1.5);
        for (var i = 0; i < 400; i++)
        {
            var x = 560 + Math.Min(i, 200) * 5;
            a.Move(x, 330); b.Move(x * 1.5, 495); a.Step(1 / 120.0); b.Step(1 / 120.0);
            Assert.Equal(a.State, b.State); Assert.Equal(a.X * 1.5, b.X, 6); Assert.Equal(a.Rot, b.Rot, 6);
        }
    }

    [Fact]
    public void SlowMovementKeepsItAwakeButTremblingDoesNot()
    {
        Pet slow = New(), shaky = New();
        for (var i = 0; i < 120 * 14; i++)
        {
            slow.Move(560 + i * .05, 330); shaky.Move(560 + i % 2, 330);
            slow.Step(1 / 120.0); shaky.Step(1 / 120.0);
        }
        Assert.NotEqual(Doing.Sleep, slow.State); Assert.Equal(Doing.Sleep, shaky.State);
    }
}

public class ClaudeWatchTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("pebble-cursor").FullName;
    readonly DateTimeOffset now = DateTimeOffset.UtcNow;
    readonly ClaudeWatch watch;
    string FilePath => Path.Combine(root, "proj", "s1.jsonl");
    public ClaudeWatchTests() { Directory.CreateDirectory(Path.Combine(root, "proj")); watch = new ClaudeWatch(root); }
    public void Dispose() => Directory.Delete(root, true);

    const string User = """{"type":"user","sessionId":"s1","message":{"content":"hi"}}""";
    const string End = """{"type":"assistant","message":{"stop_reason":"end_turn","content":[{"type":"text","text":"ok"}]}}""";
    static string Tool(string name) => $$$"""{"type":"assistant","message":{"stop_reason":"tool_use","content":[{"type":"tool_use","id":"t1","name":"{{{name}}}","input":{}}]}}""";
    void Write(double ageSeconds, params string[] lines)
    {
        File.WriteAllLines(FilePath, lines); File.SetLastWriteTimeUtc(FilePath, now.UtcDateTime.AddSeconds(-ageSeconds));
    }

    [Fact]
    public void WorkingThenFinishedOnce()
    {
        Write(2, User); Assert.Equal(Mood.Working, watch.Look(now));
        Write(1, User, End); Assert.Equal(Mood.Finished, watch.Look(now)); Assert.Equal(Mood.Idle, watch.Look(now));
    }

    [Fact] public void OldFinishIsNotNews() { Write(1, User, End); Assert.Equal(Mood.Idle, watch.Look(now)); }
    [Fact] public void QuestionAsks() { Write(1, User, Tool("AskUserQuestion")); Assert.Equal(Mood.Asking, watch.Look(now)); }

    [Theory]
    [InlineData("Edit", 2, Mood.Working)]
    [InlineData("Edit", 20, Mood.Asking)]
    [InlineData("Bash", 60, Mood.Working)]
    [InlineData("Bash", 700, Mood.Idle)]
    public void WaitingTool(string tool, double age, Mood want) { Write(age, User, Tool(tool)); Assert.Equal(want, watch.Look(now)); }

    [Fact]
    public void InterruptIsQuiet()
    {
        Write(2, User); watch.Look(now);
        Write(1, User, """{"type":"user","message":{"content":"[Request interrupted by user]"}}"""); Assert.Equal(Mood.Idle, watch.Look(now));
    }

    [Fact]
    public void ErrorShowsForAWhile()
    {
        Write(2, User); watch.Look(now);
        Write(1, User, """{"type":"assistant","isApiErrorMessage":true,"message":{"stop_reason":"stop_sequence","content":[{"type":"text","text":"API Error"}]}}""");
        Assert.Equal(Mood.Failed, watch.Look(now)); Assert.Equal(Mood.Failed, watch.Look(now.AddSeconds(5))); Assert.Equal(Mood.Idle, watch.Look(now.AddSeconds(20)));
    }

    [Fact]
    public void LongTranscriptReadsItsEnd()
    {
        var pad = $$$"""{"type":"user","message":{"content":"{{{new string('石', 2000)}}}"}}""";
        Write(1, Enumerable.Repeat(pad, 200).Append(Tool("ExitPlanMode")).ToArray()); Assert.Equal(Mood.Asking, watch.Look(now));
    }

    [Fact]
    public void NoClaudeFolderIsFine() => Assert.Equal(Mood.Idle, new ClaudeWatch(Path.Combine(root, "none")).Look(now));

    [Fact]
    public void SettingsRoundTripAndSurviveABrokenFile()
    {
        var f = Path.Combine(root, "x", "settings.json");
        new Settings { Size = 120, Shown = false }.Save(f); var s = Settings.Load(f); Assert.Equal(120, s.Size); Assert.False(s.Shown);
        File.WriteAllText(f, "{oops"); Assert.Equal(96, Settings.Load(f).Size);
        File.WriteAllText(f, """{"Size":9999}"""); Assert.Equal(180, Settings.Load(f).Size);
    }
}
