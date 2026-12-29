using System.Text;
using Pebble.Core;

namespace PebbleCursor.Core;

/// <summary>Tells from Claude Code's transcripts whether it works, waits for you, finished or failed. It only reads
/// them: it installs no hooks and works without the Pebble app. Without hooks a permission prompt can't be seen
/// directly, so a file edit that gets no result for a while is taken as one; a waiting command is not, since it
/// looks just like a slow command.</summary>
public sealed class ClaudeWatch(string root)
{
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10), EditWait = TimeSpan.FromSeconds(8), FailShown = TimeSpan.FromSeconds(15);
    const int Tail = 256 * 1024;

    readonly Dictionary<string, (DateTime Mtime, long Length, Seen Seen)> cache = new();
    readonly HashSet<string> working = new();
    DateTimeOffset failedAt = DateTimeOffset.MinValue;

    readonly record struct Seen(bool Open, string? Pending, bool Interrupted, bool Error);

    public ClaudeWatch() : this(Paths.ClaudeProjects) { }

    /// <summary>The mood to show now. Finished comes once, when a session that was working ends its turn.</summary>
    public Mood Look(DateTimeOffset now)
    {
        bool asking = false, busy = false, finished = false;
        foreach (var path in SessionScanner.Transcripts(root).Take(20))
        {
            DateTime mtime; long length;
            try { var f = new FileInfo(path); mtime = f.LastWriteTimeUtc; length = f.Length; }
            catch (IOException) { continue; }
            var age = now - new DateTimeOffset(mtime, TimeSpan.Zero);
            if (age > Fresh) { working.Remove(path); cache.Remove(path); continue; }
            Seen s;
            if (cache.TryGetValue(path, out var hit) && hit.Mtime == mtime && hit.Length == length) s = hit.Seen;
            else
            {
                try { s = Read(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                cache[path] = (mtime, length, s);
            }
            if (s.Open)
            {
                working.Add(path);
                if (s.Pending is "AskUserQuestion" or "ExitPlanMode") asking = true;
                else if (s.Pending is "Edit" or "Write" or "MultiEdit" or "NotebookEdit" && age > EditWait) asking = true;
                else busy = true;
            }
            else if (working.Remove(path) && !s.Interrupted)
            {
                if (s.Error) failedAt = now; else finished = true;
            }
        }
        if (asking) return Mood.Asking;
        if (now - failedAt < FailShown) return Mood.Failed;
        return finished ? Mood.Finished : busy ? Mood.Working : Mood.Idle;
    }

    /// <summary>Reads the end of a transcript, which may be long and being written.</summary>
    static Seen Read(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var cut = fs.Length > Tail;
        if (cut) fs.Seek(-Tail, SeekOrigin.End);
        using var r = new StreamReader(fs, Encoding.UTF8);
        if (cut) r.ReadLine();   // half a line
        var lines = new List<string>();
        while (r.ReadLine() is { } l) lines.Add(l);
        var d = Transcript.Parse(lines);
        var last = lines.FindLast(l => l.Contains("\"type\":\"assistant\"") || l.Contains("\"type\":\"user\""));
        var error = last?.Contains("\"isApiErrorMessage\":true") == true;
        return new Seen(d.TurnOpen && !error, d.PendingTool, d.Interrupted, error);
    }
}
