using System.Runtime.InteropServices;

namespace PebbleCursor;

static class Native
{
    public const int WM_INPUT = 0x00FF, WM_HOTKEY = 0x0312, GWL_EXSTYLE = -20;
    public const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;
    public static readonly IntPtr Topmost = new(-1);

    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICE { public ushort Page, Usage; public uint Flags; public IntPtr Target; }

    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint key);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, uint n, uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr h, uint command, byte[] data, ref uint size, uint header);

    /// <summary>Asks Windows for mouse buttons and wheel even when another program is in front. Mouse only: never the keyboard.</summary>
    public static bool ListenToMouse(IntPtr hwnd) =>
        RegisterRawInputDevices([new RAWINPUTDEVICE { Page = 1, Usage = 2, Flags = 0x100 /* RIDEV_INPUTSINK */, Target = hwnd }], 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());

    static readonly byte[] raw = new byte[256];

    /// <summary>The button flags and wheel amount of a WM_INPUT message, or zeros if it isn't from a mouse.</summary>
    public static (ushort Buttons, short Data) ReadMouse(IntPtr lParam)
    {
        const uint header = 24;   // RAWINPUTHEADER on 64-bit Windows; RAWMOUSE follows it
        uint size = (uint)raw.Length, got = GetRawInputData(lParam, 0x10000003 /* RID_INPUT */, raw, ref size, header);
        if (got == uint.MaxValue || got < header + 8 || BitConverter.ToUInt32(raw, 0) != 0) return default;
        return (BitConverter.ToUInt16(raw, 28), BitConverter.ToInt16(raw, 30));
    }

    /// <summary>The scale of the screen at a point: 1 at 100 %, 1.5 at 150 %.</summary>
    public static double ScaleAt(double x, double y)
    {
        var m = MonitorFromPoint(new POINT { X = (int)x, Y = (int)y }, 2);
        return GetDpiForMonitor(m, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
    }

    /// <summary>A full-screen program, game or presentation is in front.</summary>
    public static bool Fullscreen => SHQueryUserNotificationState(out var s) == 0 && s is 2 or 3 or 4;
}
