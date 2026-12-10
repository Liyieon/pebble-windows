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

    /// <summary>A message from Pebble for Claude. A session still open somewhere gets it on the clipboard and its window in
    /// front, so you paste it there and nothing runs twice; a closed one is resumed in Windows Terminal with the message as
    /// its first prompt. The text never passes through a command line: pebble-hook reads it from a file only Pebble writes.</summary>
    public static (bool ok, string note) Send(Session s, string text, bool desktop)
    {
        text = text.Trim();
        if (text.Length == 0) return (false, "訊息是空的。");
        if (text.Length > 8000) return (false, "訊息太長了（上限 8000 字）。");
        if (s.Status is Status.Working or Status.Asking) return (false, "Claude 正在忙這個工作階段，等它停下來再傳。");
        if (!SessionScanner.IsSafeId(s.Id)) return (false, "這個工作階段的編號看起來不對，沒有送出。");

        if (s.DesktopId is { } desk && SessionScanner.IsSafeId(desk))
        {
            if (!Copy(text)) return (false, "剪貼簿被別的程式占用，請再試一次。");
            Shell($"claude://code/continue?session={Uri.EscapeDataString(desk)}");
            return (true, "已複製訊息，在 Claude 裡按 Ctrl+V 再送出就好。");
        }
        if (!desktop && s.Pid is int pid && WindowOf(pid) is IntPtr hwnd && hwnd != IntPtr.Zero)
        {
            if (!Copy(text)) return (false, "剪貼簿被別的程式占用，請再試一次。");
            Native.BringForward(hwnd);
            return (true, "已複製訊息，在它的視窗按 Ctrl+V、Enter 就送出囉。");
        }

        var cwd = s.Cwd is { Length: > 0 } c && Directory.Exists(c) ? c : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (desktop)
        {
            // Claude desktop takes a prompt only for a new Code session: it fills the box, asks you to confirm the folder,
            // and waits for your Enter. https://support.claude.com/en/articles/14729294
            if (text.Length > 5000) return (false, "Claude 桌面版的訊息上限是 5000 字。");
            Shell($"claude://code/new?q={Uri.EscapeDataString(text)}&folder={Uri.EscapeDataString(cwd)}");
            return (true, "在 Claude 桌面版開好新對話了，確認資料夾後按 Enter 送出。");
        }

        var outbox = Path.Combine(Paths.Dir, "outbox");
        Directory.CreateDirectory(outbox);
        var file = Path.Combine(outbox, $"{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, text, new System.Text.UTF8Encoding(false));
        try
        {
            try
            {
                Process.Start(new ProcessStartInfo("wt.exe") { ArgumentList = { "-d", cwd, App.HookExe, "send", s.Id, file }, UseShellExecute = false });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // No Windows Terminal: the console helper opens its own console window.
                Process.Start(new ProcessStartInfo(App.HookExe) { ArgumentList = { "send", s.Id, file }, WorkingDirectory = cwd, UseShellExecute = false });
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            try { File.Delete(file); } catch (IOException) { }
            return (false, "開不了終端機：" + ex.Message);
        }
        return (true, "交給 Claude 了！它在新的終端機視窗裡接著做。");
    }

    static bool Copy(string text)
    {
        for (int i = 0; i < 5; i++)
        {
            try { System.Windows.Clipboard.SetText(text); return true; }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(60); }
        }
        return false;
    }

    static void Shell(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
