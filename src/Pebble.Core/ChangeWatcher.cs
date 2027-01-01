namespace Pebble.Core;

/// <summary>Has Windows say when something under a folder changed, so nothing is scanned while nothing happens.
/// It only says that, not what: Windows may drop or delay a notice, so a slow scan is still needed behind it.</summary>
public sealed class ChangeWatcher(string root, string filter, int maxDepth) : IDisposable
{
    FileSystemWatcher? watcher;
    volatile bool changed, broken;

    /// <summary>Starts watching, or starts again after an error, once the folder exists. Safe to call often.</summary>
    public void Ensure()
    {
        if (watcher is not null && !broken) return;
        watcher?.Dispose(); watcher = null;
        if (!Directory.Exists(root)) return;
        try
        {
            var w = new FileSystemWatcher(root, filter)
            {
                IncludeSubdirectories = maxDepth > 0,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 1 << 16,
            };
            w.Changed += OnChange; w.Created += OnChange; w.Deleted += OnChange; w.Renamed += OnChange;
            w.Error += (_, _) => { broken = true; changed = true; };
            broken = false;
            watcher = w;
            w.EnableRaisingEvents = true;
            changed = true;   // whatever happened before now was not seen
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { broken = true; }
    }

    void OnChange(object _, FileSystemEventArgs e)
    {
        // Helpers' transcripts sit deeper than the sessions' own and change nothing in the list.
        if (Path.GetRelativePath(root, e.FullPath).Count(c => c == Path.DirectorySeparatorChar) <= maxDepth) changed = true;
    }

    /// <summary>Whether anything changed since the last call.</summary>
    public bool Take()
    {
        if (!changed) return false;
        changed = false;
        return true;
    }

    public void Dispose() => watcher?.Dispose();
}
