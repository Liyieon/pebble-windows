namespace Pebble.Core;

public enum Status { Working, Asking, Finished, Stopped, Failed }

/// <summary>One row: a Claude Code session, what it last did and whether it needs you.</summary>
public sealed record Session
{
    public required string Id { get; init; }
    public string Agent { get; init; } = "claude";
    public string? Title { get; init; }
    public string? Cwd { get; init; }
    public string Project => string.IsNullOrEmpty(Cwd) ? "" : Ask.FileName(Cwd.TrimEnd('\\', '/'));
    public Status Status { get; init; }
    public string? Step { get; init; }
    public string? LastUser { get; init; }
    public string? LastAssistant { get; init; }
    public DateTimeOffset Updated { get; init; }
    /// <summary>The Claude desktop app's id for it, when the app lists it: jump with claude://code/continue?session=…</summary>
    public string? DesktopId { get; init; }
    /// <summary>The process that ran the hook's parent: used to find its terminal window.</summary>
    public int? Pid { get; init; }
    public Ask? Ask { get; init; }
    public string? TranscriptPath { get; init; }
    public string? Model { get; init; }
    /// <summary>How much conversation the last answer was given, in tokens.</summary>
    public long? ContextTokens { get; init; }
}

/// <summary>The latest thing a session's hooks said. It beats the transcript, which can only guess.</summary>
public sealed class Live
{
    public Status Kind;
    public DateTimeOffset At;
    public List<Ask> Asks = new();
    public string? Message, Step, Cwd, TranscriptPath;
    public int? Pid;

    /// <summary>Applies a hook event. Returns true when it is news worth showing (a finish or an ask).</summary>
    public bool Apply(HookEvent e)
    {
        Pid = e.Pid ?? Pid; Cwd = e.Cwd ?? Cwd; TranscriptPath = e.TranscriptPath ?? TranscriptPath;
        switch (e.Kind)
        {
            case HookKind.Started:
                Kind = Status.Working; Asks.Clear(); Step = null; At = e.At; return false;
            case HookKind.ToolRan:
                // A tool ran: whatever was asked before it (by the same helper) is settled.
                Asks.RemoveAll(a => a.Helper == e.Helper);
                Kind = Asks.Count > 0 ? Status.Asking : Status.Working; At = e.At; return false;
            case HookKind.Asks when e.Ask is not null:
                Asks.Add(e.Ask); Kind = Status.Asking; At = e.At; return true;
            case HookKind.Finished:
                if (e.Helper is not null) return false;   // a helper finishing is not the session finishing
                Kind = Status.Finished; Asks.Clear(); Message = e.Message ?? Message; At = e.At; return true;
            case HookKind.Failed:
                Kind = Status.Failed; Asks.Clear(); At = e.At; return true;
        }
        return false;
    }
}

public static class SessionScanner
{
    /// <summary>A session id safe to pass on a command line: letters, digits, '-' and '_' only (Claude Code uses UUIDs).
    /// Anything else could be read by cmd.exe or wt.exe as a second command, so it is never launched.</summary>
    public static bool IsSafeId(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= 100 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static int MaxAgeDays = 14;
    public static TimeSpan WorkingFor = TimeSpan.FromMinutes(10);

    /// <summary>Every Claude Code transcript changed in the last two weeks, newest first.</summary>
    public static IEnumerable<FileInfo> Transcripts(string root)
    {
        if (!Directory.Exists(root)) return Array.Empty<FileInfo>();
        var since = DateTime.UtcNow.AddDays(-MaxAgeDays);
        return new DirectoryInfo(root).EnumerateFiles("*.jsonl", SearchOption.TopDirectoryOnly).Concat(
                new DirectoryInfo(root).EnumerateDirectories().SelectMany(d => d.EnumerateFiles("*.jsonl", SearchOption.TopDirectoryOnly)))
            .Where(f => f.LastWriteTimeUtc >= since)
            .OrderByDescending(f => f.LastWriteTimeUtc);
    }

    /// <summary>Started by a program through the SDK or "claude -p", not by you in a terminal or the app.</summary>
    public static bool IsBackground(string? entrypoint) => entrypoint?.StartsWith("sdk-", StringComparison.Ordinal) == true;

    /// <summary>A row from the transcript, then from what the hooks said, which wins when it is newer.</summary>
    public static Session Build(string id, Digest d, DateTimeOffset fileTime, Live? live, DesktopSessions.Entry? desk, DateTimeOffset now)
    {
        var updated = d.LastTimestamp ?? fileTime;
        if (fileTime > updated) updated = fileTime;
        Status status;
        if (d.Interrupted) status = Status.Stopped;
        else if (d.TurnOpen) status = now - updated < WorkingFor ? Status.Working : Status.Stopped;
        else status = Status.Finished;

        Ask? ask = null;
        string? step = d.Step, last = d.LastAssistantText;
        if (live is not null)
        {
            // Esc sends no hook: a transcript that ends interrupted after the last hook wins.
            var transcriptStop = d.Interrupted && (d.LastTimestamp ?? fileTime) > live.At;
            if (!transcriptStop)
            {
                status = live.Kind;
                if (live.At > updated) updated = live.At;
                ask = live.Asks.LastOrDefault();
                if (live.Kind == Status.Finished && live.Message is { Length: > 0 } m) last = m;
            }
        }
        return new Session
        {
            Id = id,
            Title = desk?.Title ?? d.Title ?? (d.LastUserText is { } u ? Ask.Clip(u, 60) : null),
            Cwd = d.Cwd ?? live?.Cwd ?? desk?.Cwd,
            Status = status,
            Step = status == Status.Working ? step : null,
            LastUser = d.LastUserText is { } lu ? Ask.Clip(lu, 300) : null,
            LastAssistant = last is null ? null : Ask.Clip(last, 400),
            Updated = updated,
            DesktopId = desk?.Id,
            Pid = live?.Pid,
            Ask = ask,
            TranscriptPath = live?.TranscriptPath,
            Model = d.Model,
            ContextTokens = d.ContextTokens,
        };
    }

    /// <summary>Needs you first, then newest.</summary>
    public static List<Session> Order(IEnumerable<Session> rows) => rows
        .OrderByDescending(s => s.Status == Status.Asking)
        .ThenByDescending(s => s.Updated)
        .ToList();
}
