// pebble-hook: Claude Code runs this for each hook event (see ~/.claude/settings.json). It passes the event's JSON on to
// Pebble over 127.0.0.1 and prints Pebble's answer, if any. When Pebble is not running it exits quietly, so it never
// gets in Claude Code's way. Stands in for Perch's ~/.config/perch/hook shell script.
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

if (args.Length == 3 && args[0] == "send") return Sender.Run(args[1], args[2]);
if (args.Length < 2) return 0;
string agent = args[0], ev = args[1];
string body;
using (var stdin = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8)) body = await stdin.ReadToEndAsync();

var dir = Environment.GetEnvironmentVariable("PEBBLE_HOME") is { Length: > 0 } h
    ? Path.Combine(h, "AppData", "Roaming") : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
var serverFile = Path.Combine(dir, "Pebble", "server.json");
if (!File.Exists(serverFile)) return 0;

int port; string token;
try
{
    using var doc = JsonDocument.Parse(File.ReadAllText(serverFile));
    port = doc.RootElement.GetProperty("Port").GetInt32();
    token = doc.RootElement.GetProperty("Token").GetString() ?? "";
}
catch { return 0; }

// A request Pebble can answer waits up to an hour for you; everything else is told "go on" at once.
var wait = agent == "claude" && ev is "PermissionRequest" or "PreToolUse" ? TimeSpan.FromHours(1) : TimeSpan.FromSeconds(5);
using var http = new HttpClient { Timeout = wait };
var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/{agent}/{ev}")
{
    Content = new StringContent(body, Encoding.UTF8, "application/json"),
};
req.Headers.Add("X-Pebble-Token", token);
if (Parent.Of(Environment.ProcessId) is int ppid) req.Headers.Add("X-Pebble-Pid", ppid.ToString());
req.Headers.ExpectContinue = false;
try
{
    using var res = await http.SendAsync(req);
    var output = await res.Content.ReadAsStringAsync();
    if (res.IsSuccessStatusCode && output.Length > 0) Console.Out.WriteLine(output);
}
catch { /* Pebble closed or not listening: say nothing */ }
return 0;

static class Parent
{
    /// <summary>The parent process id (the shell Claude Code started this hook in).</summary>
    public static int? Of(int pid)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var snap = CreateToolhelp32Snapshot(0x2, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return null;
        try
        {
            var e = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (!Process32First(snap, ref e)) return null;
            do { if (e.th32ProcessID == pid) return (int)e.th32ParentProcessID; } while (Process32Next(snap, ref e));
            return null;
        }
        finally { CloseHandle(snap); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32
    {
        public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32First(IntPtr snap, ref PROCESSENTRY32 e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32Next(IntPtr snap, ref PROCESSENTRY32 e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}

/// <summary>`pebble-hook send &lt;session&gt; &lt;file&gt;`: Pebble's "message to Claude". Runs in the terminal Pebble opened: reads
/// the message from Pebble's outbox, deletes it, and resumes the session with it as the first prompt. Claude is started
/// directly with its arguments as a list, never through a shell, so nothing in the message is run as a command.</summary>
static class Sender
{
    public static int Run(string id, string file)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var appData = Environment.GetEnvironmentVariable("PEBBLE_HOME") is { Length: > 0 } h
            ? Path.Combine(h, "AppData", "Roaming") : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var outbox = Path.GetFullPath(Path.Combine(appData, "Pebble", "outbox")) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(file);
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9_-]{1,100}$")
            || !full.StartsWith(outbox, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            return Fail("Pebble：這不是 Pebble 寫的訊息，不送出。");

        string text;
        try { text = File.ReadAllText(full, Encoding.UTF8); }
        finally { try { File.Delete(full); } catch (IOException) { } }

        var claude = FindClaude();
        if (claude is null) return Fail("Pebble：找不到 claude 指令。請確認 Claude Code 已安裝，而且在 PATH 裡。");

        Console.WriteLine("Pebble：把你的訊息交給 Claude…\n");
        var psi = new ProcessStartInfo(claude.Value.exe) { UseShellExecute = false };
        foreach (var a in claude.Value.pre) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("--resume");
        psi.ArgumentList.Add(id);
        psi.ArgumentList.Add(text);
        try
        {
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Exception ex) { return Fail("Pebble：Claude 沒有啟動：" + ex.Message); }
    }

    static int Fail(string msg)
    {
        Console.WriteLine(msg);
        Console.WriteLine("按任意鍵關閉。");
        try { Console.ReadKey(true); } catch (InvalidOperationException) { }
        return 1;
    }

    /// <summary>claude.exe (native install) on PATH or in ~/.local/bin; else an npm install's claude.cmd, run as node + cli.js
    /// so no .cmd (and so no cmd.exe parsing) is involved.</summary>
    static (string exe, string[] pre)? FindClaude()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(home, ".local", "bin"))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"))
            .ToList();
        foreach (var d in dirs)
        {
            var exe = Path.Combine(d.Trim('"'), "claude.exe");
            if (File.Exists(exe)) return (exe, Array.Empty<string>());
        }
        foreach (var d in dirs)
        {
            var dir = d.Trim('"');
            if (!File.Exists(Path.Combine(dir, "claude.cmd"))) continue;
            var cli = Path.Combine(dir, "node_modules", "@anthropic-ai", "claude-code", "cli.js");
            if (!File.Exists(cli)) continue;
            var node = File.Exists(Path.Combine(dir, "node.exe")) ? Path.Combine(dir, "node.exe")
                : dirs.Select(x => Path.Combine(x.Trim('"'), "node.exe")).FirstOrDefault(File.Exists);
            if (node is not null) return (node, new[] { cli });
        }
        return null;
    }
}
