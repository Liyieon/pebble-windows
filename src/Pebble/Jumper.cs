using System.Diagnostics;
using Pebble.Core;

namespace Pebble;

/// <summary>Takes you back to a session: the Claude desktop app by its link, a running terminal by its window, or a new
/// terminal that resumes it. Perch switches to the exact terminal tab; on Windows this first version brings the window forward.</summary>
static class Jumper
{
    public static void Open(Session s)
    {
        if (s.DesktopId is { } desk && SessionScanner.IsSafeId(desk))
        {
            Shell($"claude://code/continue?session={Uri.EscapeDataString(desk)}");
            return;
        }
        if (s.Pid is int pid && WindowOf(pid) is IntPtr hwnd && hwnd != IntPtr.Zero)
        {
            Native.BringForward(hwnd);
            return;
        }
        Resume(s);
    }

    /// <summary>Walks up from the hook's parent to the first process with a window: Windows Terminal, conhost, VS Code…</summary>
    static IntPtr? WindowOf(int pid)
    {
        var parents = Native.Parents();
        for (int i = 0, p = pid; i < 12 && p > 4; i++)
        {
            try
            {
                using var proc = Process.GetProcessById(p);
                if (proc.MainWindowHandle != IntPtr.Zero) return proc.MainWindowHandle;
            }
            catch (ArgumentException) { return null; }   // gone
            if (!parents.TryGetValue(p, out var up) || up == p) break;
            p = up;
        }
        return null;
    }

    /// <summary>A session no one runs: open it again where it last ran (`claude --resume`), in Windows Terminal when there is one.</summary>
    static void Resume(Session s)
    {
        if (!SessionScanner.IsSafeId(s.Id)) return;
        var cwd = s.Cwd is { Length: > 0 } c && Directory.Exists(c) ? c : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try
        {
            Process.Start(new ProcessStartInfo("wt.exe") { ArgumentList = { "-d", cwd, "claude", "--resume", s.Id }, UseShellExecute = false });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/k", "claude", "--resume", s.Id }, WorkingDirectory = cwd, UseShellExecute = false });
        }
    }

    static void Shell(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
