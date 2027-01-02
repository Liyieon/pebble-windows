using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Pebble.Core;

/// <summary>Tokens used and what they would cost at API prices. Priced is false when some model had no price.</summary>
public readonly record struct UsageSum(long Tokens, double Cost, bool Priced);

/// <summary>One line of a breakdown: a moment, a project or a model.</summary>
public sealed record UsagePart(string Name, long Tokens, double Cost, bool Priced);

/// <summary>A stretch of days: in all, by hour (one day) or day, and by project and model, the largest first.</summary>
public sealed record UsageReport(UsageSum Total, List<(DateTimeOffset At, UsageSum Sum)> Times, List<UsagePart> Projects, List<UsagePart> Models);

/// <summary>Counts the tokens in every transcript, helpers' included, into a small database: numbers, ids and model names,
/// never what was said. It remembers how far each file was read, so a restart reads only what is new, and what was
/// counted stays when a transcript is deleted.</summary>
public sealed class UsageStore : IDisposable
{
    readonly string root;
    readonly Prices prices;
    readonly SqliteConnection db;
    readonly object gate = new();
    readonly Dictionary<string, (DateTime Mtime, long Length)> seen = new();
    readonly HashSet<string> placed = new();   // sessions whose folder is known

    public UsageStore(string root, string dbFile, Prices prices)
    {
        this.root = root; this.prices = prices;
        Directory.CreateDirectory(Path.GetDirectoryName(dbFile)!);
        try { db = Open(dbFile); }
        catch (SqliteException e) when (e.SqliteErrorCode is 11 or 26)   // damaged, or not a database: start over, keep the old one
        {
            File.Move(dbFile, dbFile + ".broken", true);
            foreach (var extra in new[] { "-wal", "-shm" }) File.Delete(dbFile + extra);
            db = Open(dbFile);
        }
        Reprice();
        using var known = Command("SELECT session FROM folder");
        using var r = known.ExecuteReader();
        while (r.Read()) placed.Add(r.GetString(0));
    }

    static SqliteConnection Open(string file)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        try
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                CREATE TABLE IF NOT EXISTS message (
                    key TEXT PRIMARY KEY, at INTEGER NOT NULL, session TEXT NOT NULL, model TEXT NOT NULL,
                    input INTEGER NOT NULL, output INTEGER NOT NULL, write5m INTEGER NOT NULL, write1h INTEGER NOT NULL,
                    read INTEGER NOT NULL, searches INTEGER NOT NULL, fast INTEGER NOT NULL, us INTEGER NOT NULL, cost REAL) WITHOUT ROWID;
                CREATE INDEX IF NOT EXISTS message_at ON message (at);
                CREATE TABLE IF NOT EXISTS file (path TEXT PRIMARY KEY, offset INTEGER NOT NULL, mark BLOB NOT NULL) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS folder (session TEXT PRIMARY KEY, path TEXT NOT NULL) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
                """;
            cmd.ExecuteNonQuery();
            return c;
        }
        catch { c.Dispose(); throw; }
    }

    SqliteCommand Command(string sql, params (string Name, object? Value)[] values)
    {
        var c = db.CreateCommand();
        c.CommandText = sql;
        foreach (var (n, v) in values) c.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return c;
    }

    /// <summary>Prices changed since the costs were worked out: work them all out again.</summary>
    void Reprice()
    {
        using (var was = Command("SELECT value FROM meta WHERE key = 'prices'"))
            if (was.ExecuteScalar() as string == prices.Version) return;
        using var tx = db.BeginTransaction();
        var costs = new List<(string Key, double? Cost)>();
        using (var all = Command("SELECT key, model, input, output, write5m, write1h, read, searches, fast, us FROM message"))
        using (var r = all.ExecuteReader())
            while (r.Read())
                costs.Add((r.GetString(0), prices.Cost(r.GetString(1),
                    new(r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6), r.GetInt64(7)), r.GetBoolean(8), r.GetBoolean(9))));
        using (var set = Command("UPDATE message SET cost = $c WHERE key = $k", ("$c", null), ("$k", "")))
            foreach (var (key, cost) in costs)
            {
                set.Parameters["$c"].Value = (object?)cost ?? DBNull.Value;
                set.Parameters["$k"].Value = key;
                set.ExecuteNonQuery();
            }
        using (var now = Command("INSERT OR REPLACE INTO meta VALUES ('prices', $v)", ("$v", prices.Version))) now.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>Counts what was added to the transcripts since the last time. True when any number changed.
    /// The very first time reads everything there is, which can take some seconds.</summary>
    public bool Update(CancellationToken stop = default)
    {
        lock (gate)
        {
            if (!Directory.Exists(root)) return false;
            // Oldest first: a resumed or forked session starts with a copy of the one before, which keeps the count.
            var files = new DirectoryInfo(root).EnumerateFiles("*.jsonl", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .OrderBy(f => f.CreationTimeUtc).ToList();
            var any = false;
            foreach (var f in files)
            {
                stop.ThrowIfCancellationRequested();
                try
                {
                    // The folder listing can lag behind a file that is being written. One left alone for a day is not.
                    var known = seen.TryGetValue(f.FullName, out var s);
                    if (known && s == (f.LastWriteTimeUtc, f.Length) && f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) continue;
                    f.Refresh();
                    if (!f.Exists) continue;
                    var state = (f.LastWriteTimeUtc, f.Length);
                    if (known && s == state) continue;
                    any |= Count(f.FullName, f.Length);
                    any |= FindFolder(f.FullName);
                    seen[f.FullName] = state;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // next time
            }
            return any;
        }
    }

    bool Count(string path, long length)
    {
        var rel = Path.GetRelativePath(root, path);
        AppendReader reader;
        using (var get = Command("SELECT offset, mark FROM file WHERE path = $p", ("$p", rel)))
        using (var r = get.ExecuteReader())
            reader = r.Read() ? new(path, r.GetInt64(0), r.GetFieldValue<byte[]>(1)) : new(path);
        if (reader.Offset == length) return false;   // read to the end before Pebble was restarted

        var session = SessionOf(rel);

        using var tx = db.BeginTransaction();
        // An answer is written once per block, each time with the count so far: the largest is the whole.
        using var put = Command("""
            INSERT INTO message VALUES ($key, $at, $session, $model, $input, $output, $write5m, $write1h, $read, $searches, $fast, $us, $cost)
            ON CONFLICT (key) DO UPDATE SET input = excluded.input, output = excluded.output, write5m = excluded.write5m, write1h = excluded.write1h,
                read = excluded.read, searches = excluded.searches, cost = excluded.cost WHERE excluded.output > output
            """, ("$key", ""), ("$at", 0L), ("$session", session), ("$model", ""), ("$input", 0L), ("$output", 0L), ("$write5m", 0L), ("$write1h", 0L),
            ("$read", 0L), ("$searches", 0L), ("$fast", false), ("$us", false), ("$cost", null));
        var changed = 0;
        reader.Read(line =>
        {
            if (Parse(line) is not { } m) return true;
            var p = put.Parameters;
            p["$key"].Value = m.Key; p["$at"].Value = m.At; p["$model"].Value = m.Model;
            p["$input"].Value = m.Tokens.Input; p["$output"].Value = m.Tokens.Output; p["$write5m"].Value = m.Tokens.CacheWrite5m;
            p["$write1h"].Value = m.Tokens.CacheWrite1h; p["$read"].Value = m.Tokens.CacheRead; p["$searches"].Value = m.Tokens.Searches;
            p["$fast"].Value = m.Fast; p["$us"].Value = m.UsOnly;
            p["$cost"].Value = (object?)prices.Cost(m.Model, m.Tokens, m.Fast, m.UsOnly) ?? DBNull.Value;
            changed += put.ExecuteNonQuery();
            return true;
        });
        using (var at = Command("INSERT OR REPLACE INTO file VALUES ($p, $o, $m)", ("$p", rel), ("$o", reader.Offset), ("$m", reader.Mark))) at.ExecuteNonQuery();
        tx.Commit();
        return changed > 0;
    }

    // <project>/<session>.jsonl, or <project>/<session>/subagents/….jsonl for its helpers
    static string SessionOf(string rel)
    {
        var parts = rel.Split(Path.DirectorySeparatorChar);
        return parts.Length > 2 ? parts[1] : Path.GetFileNameWithoutExtension(rel);
    }

    /// <summary>The folder a session was opened in. Transcripts name the one Claude is in at the time, which can be deeper;
    /// Claude Code names the transcript's own folder after the right one, with a dash for anything but letters and digits.</summary>
    bool FindFolder(string path)
    {
        var rel = Path.GetRelativePath(root, path);
        var session = SessionOf(rel);
        if (placed.Contains(session) || TranscriptFollower.Folder(path) is not { } folder) return false;
        var name = rel.Split(Path.DirectorySeparatorChar)[0];
        for (var up = folder; up is not null; up = Path.GetDirectoryName(up))
            if (string.Concat(up.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')).Equals(name, StringComparison.OrdinalIgnoreCase)) { folder = up; break; }
        using var put = Command("INSERT OR IGNORE INTO folder VALUES ($s, $p)", ("$s", session), ("$p", folder));
        put.ExecuteNonQuery();
        placed.Add(session);
        return true;
    }

    readonly record struct Message(string Key, long At, string Model, TokenCount Tokens, bool Fast, bool UsOnly);

    /// <summary>The usage on a transcript line, if it is an answer that has any.</summary>
    static Message? Parse(ReadOnlySpan<byte> line)
    {
        if (line.IndexOf("\"usage\""u8) < 0 || line.IndexOf("\"assistant\""u8) < 0) return null;   // most lines: not worth parsing
        try
        {
            var json = new Utf8JsonReader(line);
            using var doc = JsonDocument.ParseValue(ref json);
            var o = doc.RootElement;
            if (o.ValueKind != JsonValueKind.Object || Text(o, "type") != "assistant" || !Object(o, "message", out var message) || !Object(message, "usage", out var u)) return null;
            if ((Text(message, "id") ?? Text(o, "uuid")) is not { } id || Text(message, "model") is not { } model) return null;
            if (!DateTimeOffset.TryParse(Text(o, "timestamp"), System.Globalization.CultureInfo.InvariantCulture, out var at)) return null;
            long write = Number(u, "cache_creation_input_tokens"), write1h = 0;
            if (Object(u, "cache_creation", out var w)) write1h = Math.Min(write, Number(w, "ephemeral_1h_input_tokens"));
            var searches = Object(u, "server_tool_use", out var tools) ? Number(tools, "web_search_requests") : 0;
            var tokens = new TokenCount(Number(u, "input_tokens"), Number(u, "output_tokens"), write - write1h, write1h, Number(u, "cache_read_input_tokens"), searches);
            if (tokens.Total == 0) return null;   // made up by Claude Code itself, for an error message
            return new(id + "|" + Text(o, "requestId"), at.ToUnixTimeMilliseconds(), model, tokens, Text(u, "speed") == "fast", Text(u, "inference_geo") == "us");
        }
        catch (JsonException) { return null; }
    }

    static bool Object(JsonElement o, string name, out JsonElement value) => o.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object;
    static string? Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static long Number(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

    const string Sums = "TOTAL(input + output + write5m + write1h + read), TOTAL(cost), COUNT(*) = COUNT(cost)";
    static UsageSum Sum(SqliteDataReader r, int i) => new((long)r.GetDouble(i), r.GetDouble(i + 1), r.GetBoolean(i + 2));

    /// <summary>What was used from one moment up to another.</summary>
    public UsageSum Between(DateTimeOffset from, DateTimeOffset to)
    {
        lock (gate)
        {
            using var c = Command($"SELECT {Sums} FROM message WHERE at >= $from AND at < $to", ("$from", from.ToUnixTimeMilliseconds()), ("$to", to.ToUnixTimeMilliseconds()));
            using var r = c.ExecuteReader();
            r.Read();
            return Sum(r, 0);
        }
    }

    /// <summary>A whole day on this PC's clock.</summary>
    public UsageSum Day(DateOnly day) => Between(Midnight(day), Midnight(day.AddDays(1)));
    static DateTimeOffset Midnight(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local));

    /// <summary>The last so many days, today included. One day is split by hour, more by day.</summary>
    public UsageReport Report(DateOnly today, int days)
    {
        var first = today.AddDays(1 - days);
        DateTimeOffset from = Midnight(first), to = Midnight(today.AddDays(1));
        var edges = new List<DateTimeOffset>();
        if (days == 1) for (var t = from; t < to; t = t.AddHours(1)) edges.Add(t.ToLocalTime());
        else for (var d = first; d <= today; d = d.AddDays(1)) edges.Add(Midnight(d));
        edges.Add(to);
        lock (gate)
        {
            var times = new List<(DateTimeOffset, UsageSum)>();
            for (var i = 0; i + 1 < edges.Count; i++) times.Add((edges[i], Between(edges[i], edges[i + 1])));
            var folders = Parts("COALESCE(path, '')", "LEFT JOIN folder USING (session)", from, to)
                .GroupBy(p => ProjectFolder(p.Name), StringComparer.OrdinalIgnoreCase)
                .Select(g => new UsagePart(g.Key, g.Sum(p => p.Tokens), g.Sum(p => p.Cost), g.All(p => p.Priced))).ToList();
            // Two folders with the same name: show the one they are in as well.
            var twice = folders.GroupBy(p => Ask.FileName(p.Name), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var projects = folders.Select(p => p with { Name = Ask.FileName(p.Name) is var n && twice.Contains(n) && Path.GetDirectoryName(p.Name) is { } up ? Ask.FileName(up) + "\\" + n : n })
                .OrderByDescending(p => p.Tokens).ToList();
            return new(Between(from, to), times, projects, Parts("model", "", from, to));
        }
    }

    List<UsagePart> Parts(string by, string join, DateTimeOffset from, DateTimeOffset to)
    {
        using var c = Command($"SELECT {by}, {Sums} FROM message {join} WHERE at >= $from AND at < $to GROUP BY 1 ORDER BY 2 DESC",
            ("$from", from.ToUnixTimeMilliseconds()), ("$to", to.ToUnixTimeMilliseconds()));
        using var r = c.ExecuteReader();
        var all = new List<UsagePart>();
        while (r.Read()) { var u = Sum(r, 1); all.Add(new(r.GetString(0), u.Tokens, u.Cost, u.Priced)); }
        return all;
    }

    /// <summary>A worktree Claude Code made belongs to the project it was made from. What a program keeps in its own
    /// folder (".claude-mem") is one project, however many folders it has in there.</summary>
    static string ProjectFolder(string path)
    {
        path = path.TrimEnd('\\', '/');
        var i = path.Replace('/', '\\').IndexOf(@"\.claude\worktrees\", StringComparison.OrdinalIgnoreCase);
        if (i > 0) return path[..i];
        var dot = path.Replace('/', '\\').IndexOf(@"\.");
        var end = dot < 0 ? -1 : path.IndexOfAny(['\\', '/'], dot + 1);
        return end < 0 ? path : path[..end];
    }

    /// <summary>What each session used in all, its helpers included.</summary>
    public Dictionary<string, UsageSum> Sessions()
    {
        lock (gate)
        {
            using var c = Command($"SELECT session, {Sums} FROM message GROUP BY session");
            using var r = c.ExecuteReader();
            var all = new Dictionary<string, UsageSum>();
            while (r.Read()) all[r.GetString(0)] = Sum(r, 1);
            return all;
        }
    }

    public void Dispose() { lock (gate) db.Dispose(); }
}
