namespace Pebble.Core;

/// <summary>Reads the lines added to a file since the last time. Claude Code only ever adds lines to a transcript, so most
/// reads are a few kilobytes. A file that was replaced or cut short is read again from the start.</summary>
public sealed class AppendReader(string path, long offset = 0, byte[]? mark = null)
{
    /// <summary>Takes one line without its line break. False when it is not whole; only asked of a last line.</summary>
    public delegate bool LineHandler(ReadOnlySpan<byte> line);

    const int Chunk = 1 << 20, MarkSize = 64;

    /// <summary>Everything before this was read.</summary>
    public long Offset { get; private set; } = offset;
    /// <summary>The bytes just before <see cref="Offset"/>: still the same means nothing was rewritten.</summary>
    public byte[] Mark { get; private set; } = mark ?? [];
    /// <summary>How much was read from disk so far.</summary>
    public long BytesRead { get; private set; }

    /// <summary>Reads what is new, sharing the file with Claude Code which may be writing it.</summary>
    /// <param name="restarted">Called first when the file is read from the start again.</param>
    /// <param name="takeLast">Also offer a last line that has no line break yet; else it waits for one.</param>
    public void Read(LineHandler line, Action? restarted = null, bool takeLast = false)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        if (!Continues(fs)) { restarted?.Invoke(); Offset = 0; Mark = []; }
        fs.Position = Offset;

        var buffer = new byte[Math.Clamp(fs.Length - Offset + 1, 1, Chunk)];
        int held = 0, read;
        while ((read = fs.Read(buffer, held, buffer.Length - held)) > 0)
        {
            BytesRead += read;
            var end = held + read;
            int start = 0, from = held, nl;
            while ((nl = Array.IndexOf(buffer, (byte)'\n', from, end - from)) >= 0)
            {
                line(buffer.AsSpan(start, nl - start));
                start = from = nl + 1;
            }
            Advance(buffer, start);
            held = end - start;
            Buffer.BlockCopy(buffer, start, buffer, 0, held);
            if (held == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2);   // one line longer than the buffer
        }
        if (takeLast && held > 0 && line(buffer.AsSpan(0, held))) Advance(buffer, held);
    }

    bool Continues(FileStream fs)
    {
        if (fs.Length < Offset) return false;
        if (Mark.Length == 0) return true;
        var now = new byte[Mark.Length];
        fs.Position = Offset - Mark.Length;
        fs.ReadExactly(now);
        BytesRead += now.Length;
        return now.AsSpan().SequenceEqual(Mark);
    }

    void Advance(byte[] buffer, int count)
    {
        if (count == 0) return;
        Offset += count;
        var joined = Mark.Concat(buffer.AsSpan(Math.Max(0, count - MarkSize), Math.Min(count, MarkSize)).ToArray()).ToArray();
        Mark = joined[^Math.Min(joined.Length, MarkSize)..];
    }
}
