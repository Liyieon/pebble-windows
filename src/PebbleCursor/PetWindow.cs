using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PebbleCursor.Core;

namespace PebbleCursor;

/// <summary>A small clear window that carries Pebble around. Clicks go through it, it never takes the keyboard, and the
/// normal pointer stays. It moves with Pebble, so only a small patch of screen is ever redrawn.</summary>
sealed class PetWindow : Window
{
    const double Room = 2.5;   // window side, in pet sizes: fits the glow, a jump and the sleeping z's
    const int HotKey = 1;

    readonly Settings settings;
    readonly Painter painter = new();
    readonly Canvas canvas;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly DispatcherTimer slow = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(66) };
    IntPtr hwnd;
    double last, topAt;
    bool running, rendering;

    public Pet Pet { get; } = new() { SitAfter = 30, SleepAfter = 90 };
    public event Action? HotKeyPressed;
    public bool HotKeyWorks { get; private set; }

    /// <summary>Draws what the pet looks like now, in the middle of the window.</summary>
    sealed class Canvas(PetWindow w) : FrameworkElement
    {
        protected override void OnRender(DrawingContext c)
        {
            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            w.painter.Draw(c, w.Pet, new Point(ActualWidth / 2, ActualHeight / 2), w.Pet.Size * w.Pet.Unit / dpi, dpi);
        }
    }

    public PetWindow(Settings settings)
    {
        this.settings = settings;
        Title = "Pebble 游標"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true; Background = Brushes.Transparent;
        ShowInTaskbar = false; ShowActivated = false; Topmost = true; Focusable = false; IsHitTestVisible = false;
        Left = Top = -4000; Width = Height = 240;
        Content = canvas = new Canvas(this);
        RenderOptions.SetBitmapScalingMode(canvas, BitmapScalingMode.HighQuality);
        Pet.Calm = !SystemParameters.ClientAreaAnimation;
        Apply();
        slow.Tick += (_, _) => Frame();
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE) | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            HwndSource.FromHwnd(hwnd).AddHook(OnMessage);
            if (!Native.ListenToMouse(hwnd)) App.Log("RegisterRawInputDevices failed");
            HotKeyWorks = Native.RegisterHotKey(hwnd, HotKey, 0x4003 /* Ctrl+Alt, no repeat */, 0x4D /* M */);
        };
        Closed += (_, _) => { Run(false); Native.UnregisterHotKey(hwnd, HotKey); };
    }

    /// <summary>Takes over changed settings.</summary>
    public void Apply() { Pet.Size = settings.Size; Pet.Pace = settings.Pace; Pet.Gap = settings.Gap; }

    /// <summary>Shows and animates Pebble, or hides it and stops all work.</summary>
    public void Run(bool on)
    {
        if (on == running) return;
        running = on;
        if (on)
        {
            Native.GetCursorPos(out var p);
            Pet.Unit = Native.ScaleAt(p.X, p.Y);
            var d = Pet.Size * Pet.Unit; Pet.Place(p.X + d * .7, p.Y + d * .7, p.X, p.Y);
            last = clock.Elapsed.TotalSeconds; Carry(); Show(); Pace(false);
        }
        else { Pet.Release(); Pace(null); Hide(); }
    }

    /// <summary>Every screen refresh while it moves, 15 a second while it sleeps, nothing while hidden.</summary>
    void Pace(bool? asleep)
    {
        var fast = asleep == false;
        if (fast != rendering) { if (fast) CompositionTarget.Rendering += OnRendering; else CompositionTarget.Rendering -= OnRendering; rendering = fast; }
        slow.IsEnabled = asleep == true;
    }

    void OnRendering(object? _, EventArgs __) => Frame();

    void Frame()
    {
        var now = clock.Elapsed.TotalSeconds; var dt = now - last;
        var resting = Pet.State is Doing.Idle or Doing.Sit && Pet.Mood is Mood.Idle or Mood.Working;
        if (dt < (resting ? 1 / 32.0 : .004)) return;   // standing still needs only half the frames
        last = now;
        if (Native.GetCursorPos(out var p)) Pet.Move(p.X, p.Y);
        // A button let go over a window that hides its input from us (one run as administrator).
        if (((Native.GetAsyncKeyState(1) | Native.GetAsyncKeyState(2) | Native.GetAsyncKeyState(4)) & 0x8000) == 0) Pet.Release();
        Pet.Advance(Math.Min(dt, .1));
        Pet.Unit = Native.ScaleAt(Pet.X, Pet.Y);
        Carry(); canvas.InvalidateVisual();
        Pace(Pet.State == Doing.Sleep && Pet.Nap > .98);
    }

    /// <summary>Puts the window where the pet is, in real pixels, whatever the screens' scales.</summary>
    void Carry()
    {
        var side = (int)Math.Ceiling(Pet.Size * Pet.Unit * Room / 2) * 2; if (hwnd == IntPtr.Zero) new WindowInteropHelper(this).EnsureHandle();
        var now = clock.Elapsed.TotalSeconds; var raise = now - topAt > 2; if (raise) topAt = now;   // other topmost windows may have come up
        Native.SetWindowPos(hwnd, raise ? Native.Topmost : IntPtr.Zero, (int)Math.Round(Pet.X) - side / 2, (int)Math.Round(Pet.Y) - side / 2, side, side,
            Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | (raise ? 0 : Native.SWP_NOZORDER));
    }

    IntPtr OnMessage(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY) { handled = true; HotKeyPressed?.Invoke(); }
        else if (msg == Native.WM_INPUT && running)
        {
            var (b, data) = Native.ReadMouse(l);
            if ((b & (0x1 | 0x4 | 0x10)) != 0 && Native.GetCursorPos(out var p)) Pet.Press(p.X, p.Y);
            if ((b & (0x2 | 0x8 | 0x20)) != 0) Pet.Release();
            if ((b & 0x400) != 0) Pet.Wheel(-data * 100 / 120.0);
        }
        return IntPtr.Zero;
    }
}
