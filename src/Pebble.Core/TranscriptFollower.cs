using System.Text;

namespace Pebble.Core;

/// <summary>Follows one transcript. Claude Code only ever adds lines to it, so each <see cref="Update"/> reads just what
/// was added since the last one. A file that was replaced or cut short is read again from the start.</summary>
public sealed class TranscriptFollower(string path)
{
    const int Chunk = 1 << 20, MarkSize = 64;

    TranscriptParser parser = new();
    long offset;                // everything before this is parsed
    byte[] mark = [];           // the bytes just before offset: still the same means nothing was rewritten

    /// <summary>How much was read from disk so far.</summary>
    public long BytesRead { get; private set; }

    /// <summary>Reads what is new, sharing the file with Claude Code which may be writing it.</summary>
    public Digest Update()
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        if (!Continues(fs)) { parser = new(); offset = 0; mark = []; }
        fs.Position = offset;

        var buffer = new byte[Math.Clamp(fs.Length - offset + 1, 1, Chunk)];
        int held = 0, read;
        while ((read = fs.Read(buffer, held, buffer.Length - held)) > 0)
        {
            BytesRead += read;
            var end = held + read;
            int start = 0, nl;
            while ((nl = Array.IndexOf(buffer, (byte)'\n', Math.Max(start, held), end - Math.Max(start, held))) >= 0)
            {
                parser.Add(Encoding.UTF8.GetString(buffer, start, nl - start));
                start = nl + 1;
            }
            Advance(buffer, start);
            held = end - start;
            Buffer.BlockCopy(buffer, start, buffer, 0, held);
            if (held == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2);   // one line longer than the buffer
        }
        // A last line without its line break: taken when it is whole, else left until the rest arrives.
        if (held > 0 && parser.Add(Encoding.UTF8.GetString(buffer, 0, held))) Advance(buffer, held);
        return parser.Digest;
    }

    bool Continues(FileStream fs)
    {
        if (fs.Length < offset) return false;
        if (mark.Length == 0) return true;
        var now = new byte[mark.Length];
        fs.Position = offset - mark.Length;
        fs.ReadExactly(now);
        BytesRead += now.Length;
        return now.AsSpan().SequenceEqual(mark);
    }

    void Advance(byte[] buffer, int count)
    {
        if (count == 0) return;
        offset += count;
        var joined = mark.Concat(buffer.AsSpan(Math.Max(0, count - MarkSize), Math.Min(count, MarkSize)).ToArray()).ToArray();
        mark = joined[^Math.Min(joined.Length, MarkSize)..];
    }

    /// <summary>How the session was started ("cli", "claude-desktop", "sdk-cli"…), from a small read at the end of the file,
    /// else at its start. Null when neither says. Inside a message the quotes are escaped, so text can't be mistaken for it.</summary>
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
            return j < 0 ? null : s[i..j];
        }
        var tail = At(fs.Length - buffer.Length);
        if (Value(tail, tail.LastIndexOf(key, StringComparison.Ordinal)) is { } last) return last;
        var head = At(0);
        return Value(head, head.IndexOf(key, StringComparison.Ordinal));
    }
}
