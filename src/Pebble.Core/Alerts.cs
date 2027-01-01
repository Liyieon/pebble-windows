using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pebble.Core;

public enum LimitUnit { Usd, Tokens }

/// <summary>Something worth telling you once. Key says what it is about: "limit:80", "limit:100" or "context:" and a session's id.</summary>
public sealed record Alert(string Key, int Percent, string? SessionId = null, string? Title = null);

/// <summary>Your daily limit, and what Pebble should tell you about: the limit at 80% and 100%, and conversations nearly
/// full. Each of them once a day; what was told is kept in the file, so a restart doesn't repeat it.</summary>
public sealed class Alerts
{
    public const int Near = 80;
    /// <summary>A conversation left alone longer than this is no news.</summary>
    static readonly TimeSpan Recent = TimeSpan.FromMinutes(10);

    sealed record Saved(double Limit = 0, LimitUnit Unit = LimitUnit.Usd, bool Context = true, DateOnly Day = default, HashSet<string>? Told = null);

    static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    readonly string file;
    Saved s = new();

    public Alerts(string file)
    {
        this.file = file;
        try { if (File.Exists(file)) s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file), Json) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Problem = e; }
    }

    /// <summary>Why the settings could not be read, if they couldn't.</summary>
    public Exception? Problem { get; }
    /// <summary>In dollars or tokens, by Unit. 0: no limit.</summary>
    public double Limit => s.Limit;
    public LimitUnit Unit => s.Unit;
    public bool Context => s.Context;

    /// <summary>A new limit counts from the start: what was told about the old one doesn't matter.</summary>
    public void SetLimit(double limit, LimitUnit unit)
    {
        limit = double.IsFinite(limit) && limit > 0 ? limit : 0;
        if (limit == s.Limit && unit == s.Unit) return;
        Save(s with { Limit = limit, Unit = unit, Told = s.Told?.Where(k => !k.StartsWith("limit:")).ToHashSet() });
    }

    public void SetContext(bool on) => Save(s with { Context = on });

    /// <summary>How much of the limit is used, in percent. Null without a limit.</summary>
    public int? Share(UsageSum today) =>
        s.Limit > 0 ? (int)Math.Min(9999, Math.Floor((s.Unit == LimitUnit.Usd ? today.Cost : today.Tokens) / s.Limit * 100)) : null;

    /// <summary>What you have not been told yet today.</summary>
    public List<Alert> Pending(DateOnly day, UsageSum today, IEnumerable<Session> sessions, Func<string?, long, long> window, DateTimeOffset now)
    {
        var told = s.Day == day && s.Told is not null ? s.Told : new();
        var list = new List<Alert>();
        if (Share(today) is { } share && share >= Near)
        {
            var key = share >= 100 ? "limit:100" : "limit:80";
            if (!told.Contains(key)) list.Add(new(key, share));
        }
        if (s.Context)
            foreach (var x in sessions)
                if (x.ContextTokens is { } used && now - x.Updated < Recent && !told.Contains("context:" + x.Id)
                    && (int)(used * 100 / window(x.Model, used)) is >= Near and var full)
                    list.Add(new("context:" + x.Id, full, x.Id, x.Title));
        return list;
    }

    public void Told(string key, DateOnly day)
    {
        var told = s.Day == day && s.Told is not null ? s.Told.ToHashSet() : new();
        told.Add(key);
        if (key == "limit:100") told.Add("limit:80");   // it went past both at once
        Save(s with { Day = day, Told = told });
    }

    void Save(Saved now)
    {
        s = now;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(s, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // it still holds until Pebble closes
    }
}
