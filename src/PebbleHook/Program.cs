// pebble-hook: Claude Code runs this for each hook event (see ~/.claude/settings.json). It passes the event's JSON on to
// Pebble over 127.0.0.1 and prints Pebble's answer, if any. When Pebble is not running it exits quietly, so it never
// gets in Claude Code's way. Stands in for Perch's ~/.config/perch/hook shell script.
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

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
