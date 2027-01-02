using Pebble.Core;
using Xunit;

public sealed class UsageTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory().FullName;
    readonly List<UsageStore> opened = new();
    string Projects => Path.Combine(dir, "projects");
    string Db => Path.Combine(dir, "data", "usage.db");

    public void Dispose() { foreach (var s in opened) s.Dispose(); }

    UsageStore Open(Prices? prices = null) { var s = new UsageStore(Projects, Db, prices ?? new Prices()); opened.Add(s); return s; }

    string Write(string rel, params string[] lines)
    {
        var path = Path.Combine(Projects, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllText(path, string.Concat(lines.Select(l => l + "\n")));
        return path;
    }

    static string Answer(string id, int output, string model = "claude-opus-5-6", int input = 100, int write = 0, int write1h = 0, int read = 0, DateTimeOffset? at = null, string more = "") =>
        $$$"""{"type":"assistant","timestamp":"{{{(at ?? DateTimeOffset.Now).ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffZ}}}","requestId":"r{{{id}}}","uuid":"u","message":{"id":"m{{{id}}}","model":"{{{model}}}","usage":{"input_tokens":{{{input}}},"output_tokens":{{{output}}},"cache_creation_input_tokens":{{{write}}},"cache_read_input_tokens":{{{read}}},"cache_creation":{"ephemeral_5m_input_tokens":{{{write - write1h}}},"ephemeral_1h_input_tokens":{{{write1h}}} }{{{more}}} } } }""";

    static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    [Fact]
    public void AnAnswerCountsOnceHoweverOftenItIsWritten()
    {
        Write("p/a.jsonl", Answer("1", 5), Answer("1", 50), Answer("1", 20), Answer("2", 1));
        Write("p/b.jsonl", Answer("1", 50), Answer("3", 7));         // a fork starts with a copy
        var s = Open();
        Assert.True(s.Update());
        Assert.Equal(150 + 101 + 107, s.Day(Today).Tokens);
        Assert.Equal(251, s.Sessions()["a"].Tokens);
        Assert.Equal(107, s.Sessions()["b"].Tokens);
        Assert.False(s.Update());
    }

    [Fact]
    public void HelpersCountForTheirSession()
    {
        Write("p/a.jsonl", Answer("1", 10));
        Write("p/a/subagents/agent-x.jsonl", Answer("2", 20));
        Write("p/a/subagents/deeper/agent-y.jsonl", Answer("3", 30));
        var s = Open();
        s.Update();
        Assert.Equal(360, Assert.Single(s.Sessions()).Value.Tokens);
    }

    [Fact]
    public void ARestartGoesOnWhereItStoppedAndKeepsDeletedTranscripts()
    {
        var a = Write("p/a.jsonl", Answer("1", 10));
        var s = Open(); s.Update(); s.Dispose();
        Write("p/a.jsonl", Answer("2", 20));
        s = Open();
        Assert.Equal(110, s.Day(Today).Tokens);
        Assert.True(s.Update());
        Assert.Equal(230, s.Day(Today).Tokens);
        File.Delete(a);
        Assert.False(s.Update());
        Assert.Equal(230, s.Day(Today).Tokens);
    }

    [Fact]
    public void AHalfWrittenAnswerWaitsForItsRest()
    {
        var line = Answer("1", 10);
        var path = Write("p/a.jsonl");
        File.WriteAllText(path, line[..40]);
        var s = Open();
        Assert.False(s.Update());
        File.AppendAllText(path, line[40..]);
        Assert.False(s.Update());                                    // no line break yet
        File.AppendAllText(path, "\n");
        Assert.True(s.Update());
        Assert.Equal(110, s.Day(Today).Tokens);
    }

    [Fact]
    public void ADayIsThisPcsDay()
    {
        var midnight = new DateTimeOffset(DateTime.Today);
        Write("p/a.jsonl", Answer("1", 1, at: midnight.AddSeconds(-1)), Answer("2", 2, at: midnight));
        var s = Open();
        s.Update();
        Assert.Equal(102, s.Day(Today).Tokens);
        Assert.Equal(101, s.Day(Today.AddDays(-1)).Tokens);
    }

    [Fact]
    public void OnlyRealAnswersCount()
    {
        Write("p/a.jsonl", Answer("1", 0, "<synthetic>", 0), "not json \"usage\" \"assistant\"", "[\"usage\",\"assistant\"]",
            """{"type":"user","message":{"content":"\"usage\" \"assistant\""}}""",
            """{"type":"progress","data":{"message":{"type":"assistant","message":{"id":"x","model":"claude-opus-5","usage":{"output_tokens":9}}}}}""");
        var s = Open();
        Assert.False(s.Update());
        Assert.Equal(new UsageSum(0, 0, true), s.Day(Today));
    }

    [Fact]
    public void CostsFollowThePriceList()
    {
        var p = new Prices();
        var million = 1_000_000;
        // input 4, 5-minute write 5, hour write 8, read 0.2, output 20
        Assert.Equal(37.2, p.Cost("claude-opus-5-6", new(million, million, million, million, million))!.Value, 6);
        Assert.Equal(74.4, p.Cost("claude-opus-5-6", new(million, million, million, million, million), fast: true)!.Value, 6);
        Assert.Equal(4.4, p.Cost("claude-opus-5-6[1m]", new(million, 0, 0, 0, 0), usOnly: true)!.Value, 6);
        Assert.Equal(1, p.Cost("claude-haiku-4-5-20251001", new(million, 0, 0, 0, 0))!.Value, 6);
        Assert.Equal(0.01, p.Cost("claude-haiku-5-5", new(100_000, 0, 0, 0, 0))!.Value, 6);
        Assert.Equal(0.05, p.Cost("claude-haiku-5-5", new(1, 0, 0, 0, 100_000))!.Value * 10, 4);   // one token too long: the higher price
        Assert.Equal(0.1, p.Cost("claude-opus-5", new(0, 0, 0, 0, 0, 10))!.Value, 6);
        Assert.Null(p.Cost("someone-elses", new(1, 1, 0, 0, 0)));
        Assert.Null(p.Cost("claude-haiku-5-5", new(1, 1, 0, 0, 0), fast: true));
        Assert.Equal(1_000_000, p.Window("claude-opus-5-6", 10));
        Assert.Equal(200_000, p.Window("claude-sonnet-4-6", 10));
        Assert.Equal(1_000_000, p.Window("claude-sonnet-4-6", 200_001));
    }

    [Fact]
    public void YourOwnPricesReplaceAndReprice()
    {
        Write("p/a.jsonl", Answer("1", 0, input: 1_000_000), Answer("2", 0, "new-model", 1_000_000));
        var s = Open(); s.Update();
        Assert.Equal(new UsageSum(2_000_000, 4, false), s.Day(Today));
        s.Dispose();

        var own = Path.Combine(dir, "prices.json");
        File.WriteAllText(own, """{"models":{"new-model":{"input":3,"output":1,"cacheRead":1}}}""");
        s = Open(new Prices(own));
        Assert.Equal(new UsageSum(2_000_000, 7, true), s.Day(Today));

        File.WriteAllText(own, """{"models":{"new-model":{"input":3,"output":1}}}""");
        Assert.Equal(0.3, new Prices(own).Cost("new-model", new(0, 0, 0, 0, 1_000_000))!.Value, 6);
        File.WriteAllText(own, """{"models":{"new-model":{"output":1}}}""");
        Assert.NotNull(new Prices(own).Problem);                     // no input price: say so, don't count it as free
        File.WriteAllText(own, "{ oops");
        var broken = new Prices(own);
        Assert.NotNull(broken.Problem);
        Assert.NotNull(broken.Find("claude-opus-5-6"));
    }

    [Fact]
    public void ADamagedDatabaseIsSetAsideAndCountedAgain()
    {
        Write("p/a.jsonl", Answer("1", 10));
        Directory.CreateDirectory(Path.GetDirectoryName(Db)!);
        File.WriteAllText(Db, new string('x', 5000));
        var s = Open();
        Assert.True(s.Update());
        Assert.Equal(110, s.Day(Today).Tokens);
        Assert.True(File.Exists(Db + ".broken"));
    }

    [Fact]
    public void TheDigestKnowsHowFullTheConversationIs()
    {
        var d = Transcript.Parse([Answer("1", 9, input: 1, write: 2, read: 3), Answer("2", 9, "<synthetic>", 0)]);
        Assert.Equal((6, "claude-opus-5-6"), (d.ContextTokens, d.Model));
        Assert.Null(Transcript.Parse([Answer("1", 9), """{"type":"system","subtype":"compact_boundary"}"""]).ContextTokens);
    }

    static string In(string cwd) => $$"""{"type":"user","cwd":{{System.Text.Json.JsonSerializer.Serialize(cwd)}},"message":{"content":"hi"} }""";

    [Fact]
    public void AReportSplitsByDayProjectAndModel()
    {
        var now = DateTimeOffset.Now;
        Write("p/a.jsonl", In(@"C:\work\one"), Answer("1", 100), In(@"C:\work\one\src"), Answer("2", 100, "claude-haiku-5-5", at: now.AddDays(-2)));
        Write("p/a/subagents/h.jsonl", In(@"C:\elsewhere"), Answer("3", 100));
        Write("q/b.jsonl", In(@"C:\work\one\.claude\worktrees\x-1"), Answer("4", 100));
        Write("r/c.jsonl", In(@"C:\work\two"), Answer("5", 50, "mystery"), Answer("6", 1, at: now.AddDays(-7)));
        Write("s/d.jsonl", Answer("7", 20));                          // never says where it was
        var s = Open(); s.Update();

        var week = s.Report(Today, 7);
        Assert.Equal(7, week.Times.Count);
        Assert.Equal(600 + 150 + 120, week.Times[6].Sum.Tokens);
        Assert.Equal(200, week.Times[4].Sum.Tokens);
        Assert.Equal(week.Total.Tokens, week.Times.Sum(t => t.Sum.Tokens));
        Assert.Equal(new[] { ("one", 800L), ("two", 150L), ("", 120L) }, week.Projects.Select(p => (p.Name, p.Tokens)));
        Assert.Equal(new[] { "claude-opus-5-6", "claude-haiku-5-5", "mystery" }, week.Models.Select(m => m.Name));
        Assert.False(week.Models[2].Priced);

        var day = s.Report(Today, 1);
        Assert.Equal(24, day.Times.Count);                            // no clock change today
        Assert.Equal(870, day.Times.Sum(t => t.Sum.Tokens));
        var month = s.Report(Today, 30);
        Assert.Equal((101, 200), (month.Times[22].Sum.Tokens, month.Times[27].Sum.Tokens));
    }

    [Fact]
    public void ProjectsWithTheSameNameAreToldApart()
    {
        Write("p/a.jsonl", In(@"C:\x\app"), Answer("1", 2));
        Write("q/b.jsonl", In(@"C:\y\app"), Answer("2", 1));
        var s = Open(); s.Update();
        Assert.Equal(new[] { @"x\app", @"y\app" }, s.Report(Today, 1).Projects.Select(p => p.Name));
    }

    [Fact]
    public void AProjectIsTheFolderTheSessionWasOpenedIn()
    {
        Write("C--Extra----My-app/a.jsonl", In(@"C:\Extra 領域\My app\src\deep"), Answer("1", 3));
        Write("x/b.jsonl", In(@"C:\me\.tool\runs\1"), Answer("2", 2));
        Write("y/c.jsonl", In(@"C:\me\.tool\runs\2"), Answer("3", 1));
        var s = Open(); s.Update();
        Assert.Equal(new[] { (".tool", 203L), ("My app", 103L) }, s.Report(Today, 1).Projects.Select(p => (p.Name, p.Tokens)));
    }

    [Fact]
    public void ACountFromBeforeFoldersWereKeptFindsThem()
    {
        Write("p/a.jsonl", In(@"C:\x\app"), Answer("1", 2));
        var s = Open(); s.Update(); s.Dispose();
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Db};Pooling=False"))
        {
            db.Open();
            using var c = db.CreateCommand(); c.CommandText = "DROP TABLE folder"; c.ExecuteNonQuery();
        }
        s = Open(); s.Update();
        Assert.Equal("app", Assert.Single(s.Report(Today, 1).Projects).Name);
    }
}
