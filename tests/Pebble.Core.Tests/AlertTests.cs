using Pebble.Core;
using Xunit;

public sealed class AlertTests
{
    readonly string file = Path.Combine(Directory.CreateTempSubdirectory().FullName, "pebble", "alerts.json");
    static readonly DateOnly Day = new(2027, 1, 1);
    static readonly DateTimeOffset Now = DateTimeOffset.Now;

    static UsageSum Spent(double cost, long tokens = 0) => new(tokens, cost, true);
    static Session Row(string id, long used, int minutesAgo = 0) => new() { Id = id, ContextTokens = used, Updated = Now.AddMinutes(-minutesAgo) };
    static List<Alert> Ask(Alerts a, UsageSum today, DateOnly? day = null, params Session[] rows) => a.Pending(day ?? Day, today, rows, (_, _) => 1000, Now);

    [Fact]
    public void EachStepOfTheLimitIsToldOnceADay()
    {
        var a = new Alerts(file);
        Assert.Empty(Ask(a, Spent(1e6)));                             // no limit
        a.SetLimit(50, LimitUnit.Usd);
        Assert.Empty(Ask(a, Spent(39.9)));
        Assert.Equal("limit:80", Assert.Single(Ask(a, Spent(40))).Key);
        Assert.Single(Ask(a, Spent(41)));                             // until it has been shown
        a.Told("limit:80", Day);
        Assert.Empty(Ask(a, Spent(49.9)));
        Assert.Equal(new Alert("limit:100", 104), Assert.Single(Ask(a, Spent(52))));
        a.Told("limit:100", Day);
        a = new Alerts(file);                                         // a restart
        Assert.Empty(Ask(a, Spent(90)));
        Assert.Equal("limit:80", Assert.Single(Ask(a, Spent(45), Day.AddDays(1))).Key);
    }

    [Fact]
    public void GoingPastBothAtOnceIsOneReminder()
    {
        var a = new Alerts(file);
        a.SetLimit(1000, LimitUnit.Tokens);
        Assert.Equal("limit:100", Assert.Single(Ask(a, Spent(0, 1500))).Key);
        a.Told("limit:100", Day);
        Assert.Empty(Ask(a, Spent(0, 900)));
        a.SetLimit(2000, LimitUnit.Tokens);                           // a new limit starts over
        Assert.Equal("limit:80", Assert.Single(Ask(a, Spent(0, 1700))).Key);
    }

    [Fact]
    public void ANearlyFullConversationIsToldOnceWhileItIsInUse()
    {
        var a = new Alerts(file);
        var rows = new[] { Row("full", 800), Row("half", 500), Row("old", 990, 60) };
        Assert.Equal("full", Assert.Single(Ask(a, default, null, rows)).SessionId);
        a.Told("context:full", Day);
        Assert.Empty(Ask(a, default, null, rows));
        Assert.Single(Ask(a, default, Day.AddDays(1), rows));
        a.SetContext(false);
        Assert.Empty(Ask(a, default, Day.AddDays(1), rows));
    }

    [Fact]
    public void ADamagedFileMeansNoLimit()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{ oops");
        var a = new Alerts(file);
        Assert.NotNull(a.Problem);
        Assert.Equal(0, a.Limit);
    }
}
