using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Pebble.Core;

/// <summary>Listens on 127.0.0.1 for what Claude Code's hooks post through pebble-hook.exe. A request Pebble can answer
/// is held open until you answer in the pill, it is settled elsewhere, or the hook goes away. Ported from Perch's HookServer.</summary>
public sealed class HookServer : IDisposable
{
    public event Action<HookEvent>? OnEvent;
    /// <summary>A held request's hook went away (answered in the app, or the session ended), or was let go.</summary>
    public event Action<string>? OnAbandoned;

    /// <summary>Whether a session's own prompt runs alongside the hook (the Claude desktop app). Elsewhere (a terminal)
    /// the prompt waits for the hook, so holding it would freeze the session: those are answered at once with no decision.</summary>
    public Func<string, bool> Alongside { get; set; } = _ => false;
    /// <summary>How long a PreToolUse question is held before the agent's own prompt is let through.</summary>
    public TimeSpan QuestionHold { get; set; } = TimeSpan.FromSeconds(120);

    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly ConcurrentDictionary<string, TaskCompletionSource<string>> held = new();
    readonly CancellationTokenSource stop = new();
    public string Token { get; } = ServerInfo.NewToken();
    public int Port { get; private set; }

    public ServerInfo Start()
    {
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoop);
        return new ServerInfo(Port, Token, Environment.ProcessId);
    }

    /// <summary>Sends your answer to a held hook. False when it came too late.</summary>
    public bool Answer(string askId, string replyJson) => held.TryRemove(askId, out var t) && t.TrySetResult(replyJson);

    async Task AcceptLoop()
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await listener.AcceptTcpClientAsync(stop.Token); } catch { return; }
            _ = Task.Run(() => Handle(c));
        }
    }

    async Task Handle(TcpClient c)
    {
        using var _ = c;
        var s = c.GetStream();
        var req = await ReadRequest(s, TimeSpan.FromSeconds(3));
        if (req is null) return;
        var (path, body, headers) = req.Value;
        if (!headers.TryGetValue("x-pebble-token", out var tok) || !FixedEquals(tok, Token)) { await Respond(s, "", 403); return; }
        var parts = path.Trim('/').Split('/');
        if (parts.Length != 2 || parts[0] != "claude") { await Respond(s, ""); return; }
        var id = Guid.NewGuid().ToString();
        int? pid = headers.TryGetValue("x-pebble-pid", out var p) && int.TryParse(p, out var n) ? n : null;
        var ev = HookEvent.Parse(parts[0], parts[1], body, id, DateTimeOffset.Now, pid);
        if (ev is null) { await Respond(s, ""); return; }

        if (ev.Kind == HookKind.Asks && ev.Ask is { } ask && Alongside(ev.SessionId))
        {
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            held[id] = tcs;
            OnEvent?.Invoke(ev);
            // A question also waits in the app, which can't take it while we hold it: let it go there after a while.
            var limit = ask.ViaPreToolUse || ask.Kind == AskKind.Question ? QuestionHold : TimeSpan.FromHours(1);
            var gone = WatchClosed(s);
            var done = await Task.WhenAny(tcs.Task, gone, Task.Delay(limit, stop.Token).ContinueWith(_ => { }));
            if (done == tcs.Task) { await Respond(s, tcs.Task.Result); return; }
            held.TryRemove(id, out var _x);
            if (done != gone) await Respond(s, "");   // let go: the agent's own prompt shows
            OnAbandoned?.Invoke(id);
            return;
        }
        await Respond(s, "");
        // Answered already with no decision: the pill shows it, and Open takes you to where it is asked.
        if (ev.Ask is { } a) ev = ev with { Ask = a with { Answerable = false } };
        OnEvent?.Invoke(ev);
    }

    /// <summary>Completes when the hook closes its side (the app answered first, or the session ended).</summary>
    static async Task WatchClosed(NetworkStream s)
    {
        var buf = new byte[1];
        try { while (await s.ReadAsync(buf) > 0) { } } catch { }
    }

    static bool FixedEquals(string a, string b) =>
        System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    static async Task Respond(NetworkStream s, string body, int code = 200)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var head = $"HTTP/1.1 {code} {(code == 200 ? "OK" : "Forbidden")}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
        try { await s.WriteAsync(Encoding.ASCII.GetBytes(head)); await s.WriteAsync(bytes); await s.FlushAsync(); } catch { }
    }

    /// <summary>Path, body and lowercase headers of a small HTTP POST.</summary>
    static async Task<(string, string, Dictionary<string, string>)?> ReadRequest(NetworkStream s, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var data = new List<byte>(); var buf = new byte[65536];
        int headerEnd = -1, length = 0;
        try
        {
            while (true)
            {
                var n = await s.ReadAsync(buf, cts.Token);
                if (n <= 0) break;
                data.AddRange(buf.AsSpan(0, n).ToArray());
                if (headerEnd < 0 && IndexOf(data, "\r\n\r\n"u8) is var i and >= 0)
                {
                    headerEnd = i;
                    foreach (var line in Encoding.ASCII.GetString(data.GetRange(0, i).ToArray()).Split("\r\n"))
                        if (line.StartsWith("content-length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(line[15..].Trim(), out length);
                }
                if (headerEnd >= 0 && data.Count - headerEnd - 4 >= length) break;
                if (data.Count > 8_000_000) return null;
            }
        }
        catch (OperationCanceledException) { return null; }
        if (headerEnd < 0) return null;
        var lines = Encoding.ASCII.GetString(data.GetRange(0, headerEnd).ToArray()).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length < 2) return null;
        var headers = new Dictionary<string, string>();
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].ToLowerInvariant()] = line[(colon + 1)..].Trim();
        }
        var body = Encoding.UTF8.GetString(data.GetRange(headerEnd + 4, Math.Min(length, data.Count - headerEnd - 4)).ToArray());
        return (first[1], body, headers);
    }

    static int IndexOf(List<byte> d, ReadOnlySpan<byte> pat)
    {
        for (int i = 0; i + pat.Length <= d.Count; i++)
        {
            int j = 0;
            while (j < pat.Length && d[i + j] == pat[j]) j++;
            if (j == pat.Length) return i;
        }
        return -1;
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
        foreach (var t in held.Values) t.TrySetResult("");
    }
}
