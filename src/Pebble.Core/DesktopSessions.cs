using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pebble.Core;

/// <summary>The Claude desktop app keeps its own list of Code sessions: maps a transcript id to the app's id and title.
/// Layout copied from the Mac (claude-code-sessions/&lt;account&gt;/&lt;org&gt;/local_*.json); the Windows path is a guess.</summary>
public sealed class DesktopSessions(string root)
{
    public sealed record Entry(string Id, string? Title, string? Cwd, bool Archived);

    public static DesktopSessions Shared { get; } = new(Paths.DesktopSessions);

    readonly Dictionary<string, (DateTime Mtime, string Cli, Entry Entry)> cache = new();
    readonly object gate = new();

    /// <summary>Keys are transcript ids (the app calls them cliSessionId).</summary>
    public Dictionary<string, Entry> Index()
    {
        lock (gate)
        {
            var fresh = new Dictionary<string, (DateTime, string, Entry)>();
            if (Directory.Exists(root))
            {
                foreach (var file in Directory.EnumerateFiles(root, "local_*.json", SearchOption.AllDirectories))
                {
                    var mtime = File.GetLastWriteTimeUtc(file);
                    if (cache.TryGetValue(file, out var hit) && hit.Mtime == mtime) { fresh[file] = hit; continue; }
                    try
                    {
                        if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject o) continue;
                        var cli = Transcript.S(o, "cliSessionId"); var id = Transcript.S(o, "sessionId");
                        if (cli is null || id is null) continue;
                        var archived = o["isArchived"]?.GetValue<bool>() == true
                            || (o["spawnedFrom"] as JsonObject)?["btw"]?.GetValue<bool>() == true;
                        fresh[file] = (mtime, cli, new Entry(id, Transcript.S(o, "title"), Transcript.S(o, "cwd"), archived));
                    }
                    catch (Exception e) when (e is IOException or JsonException or InvalidOperationException) { }
                }
            }
            cache.Clear();
            foreach (var (k, v) in fresh) cache[k] = v;
            var result = new Dictionary<string, Entry>();
            foreach (var (_, cli, entry) in fresh.Values) result.TryAdd(cli, entry);
            return result;
        }
    }
}
