namespace Pebble.Core;

/// <summary>Keeps every session's latest state: transcripts scanned on a timer, hooks applied as they arrive.</summary>
public sealed class SessionStore(string projectsRoot, DesktopSessions desktop)
{
    readonly object gate = new();
    readonly Dictionary<string, Live> live = new();
    readonly Dictionary<string, (DateTime Mtime, Digest Digest)> digests = new();
    List<Session> rows = new();

    public SessionStore() : this(Paths.ClaudeProjects, DesktopSessions.Shared) { }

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

    /// <summary>Reads changed transcripts and rebuilds the rows.</summary>
    public List<Session> Refresh(DateTimeOffset now)
    {
        var desk = desktop.Index();
        var files = SessionScanner.Transcripts(projectsRoot).Take(80).ToList();
        var found = new List<Session>();
        var seen = new HashSet<string>();
        foreach (var f in files)
        {
            var id = Path.GetFileNameWithoutExtension(f);
            var mtime = File.GetLastWriteTimeUtc(f);
            Digest d;
            lock (gate)
            {
                if (digests.TryGetValue(f, out var hit) && hit.Mtime == mtime) d = hit.Digest;
                else
                {
                    try { d = SessionScanner.Read(f); } catch (IOException) { continue; }
                    digests[f] = (mtime, d);
                }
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
        // Sessions the hooks told about before any transcript line was written.
        lock (gate)
            foreach (var (id, l) in live)
                if (!seen.Contains(id))
                    found.Add(SessionScanner.Build(id, new Digest { Cwd = l.Cwd }, l.At, l, desk.GetValueOrDefault(id), now));
        var ordered = SessionScanner.Order(found);
        lock (gate) rows = ordered;
        return ordered;
    }

    public List<Session> Rows { get { lock (gate) return rows; } }
}
