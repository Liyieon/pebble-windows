namespace Pebble.Core;

/// <summary>Keeps every session's latest state: transcripts read as they grow, hooks applied as they arrive.</summary>
public sealed class SessionStore(string projectsRoot, DesktopSessions desktop)
{
    const int MaxTranscripts = 80;
    readonly object gate = new();
    readonly object scanning = new();   // one scan at a time; held while reading files, so hooks never wait for it
    readonly Dictionary<string, Live> live = new();
    readonly Dictionary<string, (DateTime Mtime, long Length, TranscriptFollower Follower, Digest Digest)> digests = new();
    readonly Dictionary<string, (DateTime Mtime, long Length, string? Entrypoint)> starts = new();
    List<Session> rows = new();

    public SessionStore() : this(Paths.ClaudeProjects, DesktopSessions.Shared) { }

    /// <summary>Also list sessions a program started in the background (claude-mem's observers, for one). One that asks you
    /// something is listed either way.</summary>
    public bool ShowBackground { get; set; }

    /// <summary>Whether the list leaves this session out, so the pill should not announce it.</summary>
    public bool Hides(string sessionId)
    {
        string? path;
        lock (gate)
        {
            if (!live.TryGetValue(sessionId, out var l) || l.Asks.Count > 0) return false;
            path = l.TranscriptPath;
        }
        return Hidden(sessionId, path is null ? null : new FileInfo(path)) && !IsDesktop(sessionId);
    }

    bool Hidden(string id, FileInfo? f)
    {
        if (ShowBackground || f is null || !f.Exists) return false;
        lock (gate)
        {
            if (live.TryGetValue(id, out var l) && l.Asks.Count > 0) return false;
            if (starts.TryGetValue(f.FullName, out var hit) && hit.Mtime == f.LastWriteTimeUtc && hit.Length == f.Length)
                return SessionScanner.IsBackground(hit.Entrypoint);
        }
        string? start;
        try { start = TranscriptFollower.Entrypoint(f.FullName); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        lock (gate) starts[f.FullName] = (f.LastWriteTimeUtc, f.Length, start);
        return SessionScanner.IsBackground(start);
    }

    /// <summary>Returns true when the event is news (a finish or a question) the pill should show.</summary>
    public bool Apply(HookEvent e)
    {
        lock (gate)
        {
            if (!live.TryGetValue(e.SessionId, out var l)) live[e.SessionId] = l = new Live { At = e.At };
            return l.Apply(e);
        }
    }

    /// <summary>A held request was answered elsewhere or let go: it no longer waits on you here.</summary>
    public void Settle(string askId)
    {
        lock (gate)
            foreach (var l in live.Values)
                if (l.Asks.RemoveAll(a => a.Id == askId) > 0 && l.Asks.Count == 0 && l.Kind == Status.Asking) l.Kind = Status.Working;
    }

    public Ask? FindAsk(string askId)
    {
        lock (gate) return live.Values.SelectMany(l => l.Asks).FirstOrDefault(a => a.Id == askId);
    }

    public bool IsDesktop(string sessionId) => desktop.Index().ContainsKey(sessionId);

    /// <summary>Reads what was added to changed transcripts and rebuilds the rows.</summary>
    public List<Session> Refresh(DateTimeOffset now)
    {
        lock (scanning) return Scan(now);
    }

    List<Session> Scan(DateTimeOffset now)
    {
        var desk = desktop.Index();
        var files = SessionScanner.Transcripts(projectsRoot).ToList();
        var found = new List<Session>();
        var seen = new HashSet<string>();
        var hidden = new HashSet<string>();
        var taken = 0;
        foreach (var f in files)
        {
            if (taken == MaxTranscripts) break;
            f.Refresh();   // the folder listing can lag behind a file that is being written
            if (!f.Exists) continue;
            var id = Path.GetFileNameWithoutExtension(f.Name);
            if (!desk.ContainsKey(id) && Hidden(id, f)) { hidden.Add(id); continue; }
            taken++;
            var mtime = f.LastWriteTimeUtc;
            Digest d;
            if (digests.TryGetValue(f.FullName, out var hit) && hit.Mtime == mtime && hit.Length == f.Length) d = hit.Digest;
            else
            {
                var follower = hit.Follower ?? new TranscriptFollower(f.FullName);
                try { d = follower.Update(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }   // the others still show
                digests[f.FullName] = (mtime, f.Length, follower, d);
            }
            if (d.LastRole is null) continue;   // nothing said yet
            id = d.SessionId ?? id;
            if (!seen.Add(id)) continue;
            desk.TryGetValue(id, out var entry);
            if (entry?.Archived == true) continue;
            Live? l;
            lock (gate) live.TryGetValue(id, out l);
            found.Add(SessionScanner.Build(id, d, new DateTimeOffset(mtime, TimeSpan.Zero), l, entry, now));
        }
        // Forget transcripts that are gone or too old to list.
        var present = files.Select(f => f.FullName).ToHashSet();
        foreach (var gone in digests.Keys.Where(k => !present.Contains(k)).ToList()) digests.Remove(gone);
        // Sessions the hooks told about before any transcript line was written.
        lock (gate)
        {
            foreach (var gone in starts.Keys.Where(k => !present.Contains(k)).ToList()) starts.Remove(gone);
            foreach (var (id, l) in live)
                if (!seen.Contains(id) && !hidden.Contains(id))
                    found.Add(SessionScanner.Build(id, new Digest { Cwd = l.Cwd }, l.At, l, desk.GetValueOrDefault(id), now));
        }
        var ordered = SessionScanner.Order(found);
        lock (gate) rows = ordered;
        return ordered;
    }

    public List<Session> Rows { get { lock (gate) return rows; } }
}
