using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pebble.Core;

/// <summary>Keeps one transcript's digest up to date, reading only what was added to it.</summary>
public sealed class TranscriptFollower(string path)
{
    readonly AppendReader reader = new(path);
    TranscriptParser parser = new();

    /// <summary>How much was read from disk so far.</summary>
    public long BytesRead => reader.BytesRead;

    public Digest Update()
    {
        reader.Read(line => parser.Add(Encoding.UTF8.GetString(line)), () => parser = new(), takeLast: true);
        return parser.Digest;
    }

    /// <summary>How the session was started ("cli", "claude-desktop", "sdk-cli"…), from a small read at the end of the file,
    /// else at its start. Null when neither says.
    /// A program started from inside a session inherits that session's name for it and says so: "sdk-in-claude-desktop". Inside a message the quotes are escaped, so text can't be mistaken for it.</summary>
    public static string? Entrypoint(string path)
    {
        const string key = "\"entrypoint\":\"";
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        var buffer = new byte[Math.Min(fs.Length, 1 << 16)];
        string At(long position)
        {
            fs.Position = position;
            return Encoding.UTF8.GetString(buffer, 0, fs.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false));
        }
        static string? Value(string s, int i)
        {
            if (i < 0) return null;
            i += key.Length;
            var j = s.IndexOf('"', i);
            if (j < 0) return null;
            return s.AsSpan(j + 1).StartsWith(",\"entrypointInherited\":true") ? "sdk-in-" + s[i..j] : s[i..j];
        }
        var tail = At(fs.Length - buffer.Length);
        if (Value(tail, tail.LastIndexOf(key, StringComparison.Ordinal)) is { } last) return last;
        var head = At(0);
        return Value(head, head.IndexOf(key, StringComparison.Ordinal));
    }

    /// <summary>The first folder a transcript names, from its first lines. Null when they don't say.</summary>
    public static string? Folder(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs, Encoding.UTF8);
        for (var i = 0; i < 50 && r.ReadLine() is { } line; i++)
        {
            if (!line.Contains("\"cwd\"")) continue;
            try { if (JsonNode.Parse(line) is JsonObject o && o["cwd"] is JsonValue v && v.TryGetValue(out string? cwd) && cwd.Length > 0) return cwd; }
            catch (JsonException) { }   // half written
        }
        return null;
    }
}
