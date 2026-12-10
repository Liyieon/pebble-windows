using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Pebble.Core;

namespace Pebble;

/// <summary>The pill at the top centre of the screen, where Perch has the notch. It hosts the web interface in ui/, which
/// draws the snapshot it is given and reports what you chose. The window only sizes itself and handles hotkeys.</summary>
public partial class PillWindow : Window
{
    readonly App app;
    IntPtr hwnd;
    HwndSource? source;
    bool ready;
    List<Session> last = new();
    bool lastHooks;
    const int HkList = 1, HkAllow = 2, HkDeny = 3, HkOpen = 4, HkAway = 5;
    bool askKeys;

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public PillWindow(App app)
    {
        this.app = app;
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            source = HwndSource.FromHwnd(hwnd);
            source.AddHook(WndProc);
            var ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_TOOLWINDOW);
            Clip(Width, Height);
            Native.RegisterHotKey(hwnd, HkList, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, 0x50); // P
        };
        Deactivated += (_, _) => Post(new JsonObject { ["type"] = "blur" });
        Loaded += async (_, _) => await StartWeb();
        Place(52, 36);
    }

    async Task StartWeb()
    {
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pebble", "WebView2");
        var env = await CoreWebView2Environment.CreateAsync(null, data);
        await Web.EnsureCoreWebView2Async(env);
        var core = Web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("PEBBLE_DEVTOOLS") is not null;
        core.SetVirtualHostNameToFolderMapping("pebble.local", Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.Deny);
        core.WebMessageReceived += (_, e) => { if (e.Source.StartsWith("https://pebble.local/")) OnMessage(e.WebMessageAsJson); };
        // The pill only ever shows its own page: no other site, no new windows, no downloads.
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://pebble.local/")) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.NavigationCompleted += (_, _) => { ready = true; ShowSnapshot(last, lastHooks); };
        core.Navigate("https://pebble.local/index.html");
    }

    public void ShowSnapshot(List<Session> sessions, bool hooks)
    {
        last = sessions; lastHooks = hooks;
        if (!ready) return;
        var node = new JsonObject
        {
            ["type"] = "snapshot",
            ["hooks"] = hooks,
            ["now"] = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
            ["sessions"] = JsonSerializer.SerializeToNode(sessions.Take(40).Select(View), Json),
        };
        Post(node);
    }

    /// <summary>What the interface needs of a session, nothing more.</summary>
    static object View(Session s) => new
    {
        s.Id, s.Title, s.Project, s.Status, s.Step, s.LastUser, s.LastAssistant,
        Updated = s.Updated.ToUnixTimeMilliseconds(),
        Desktop = s.DesktopId is not null,
        Ask = s.Ask is null ? null : new
        {
            s.Ask.Id, s.Ask.Kind, s.Ask.Title, s.Ask.Subject, s.Ask.Answerable,
            Options = s.Ask.Questions.Count == 1 && !s.Ask.Questions[0].MultiSelect ? s.Ask.Questions[0].Options : null,
        },
    };

    /// <summary>A session finished or asks for you: the pill grows with it, without taking the keyboard.</summary>
    public void Announce(string sessionId, string? askId) =>
        Post(new JsonObject { ["type"] = "news", ["sessionId"] = sessionId, ["askId"] = askId });

    public void Toggle()
    {
        Activate();
        Post(new JsonObject { ["type"] = "toggle" });
    }

    void Post(JsonObject o)
    {
        if (ready) Web.CoreWebView2.PostWebMessageAsJson(o.ToJsonString());
    }

    void OnMessage(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject m) return;
        string S(string k) => m[k]?.GetValue<string>() ?? "";
        switch (S("type"))
        {
            case "size":
                Place(m["w"]?.GetValue<double>() ?? 52, m["h"]?.GetValue<double>() ?? 36);
                break;
            case "answer":
                var ok = app.Answer(S("askId"), S("choice"));
                Post(new JsonObject { ["type"] = "answered", ["askId"] = S("askId"), ["ok"] = ok });
                break;
            case "open":
                if (app.Store.Rows.FirstOrDefault(s => s.Id == S("sessionId")) is { } row) Jumper.Open(row);
                break;
            case "hooks":
                app.SetHooks(m["on"]?.GetValue<bool>() ?? true);
                break;
            case "askKeys":
                SetAskKeys(m["on"]?.GetValue<bool>() ?? false);
                break;
            case "ready":
                ShowSnapshot(last, lastHooks);
                break;
        }
    }

    /// <summary>Allow, deny and open answer to keys only while something asks or just finished, like Perch.</summary>
    void SetAskKeys(bool on)
    {
        if (on == askKeys || hwnd == IntPtr.Zero) return;
        askKeys = on;
        uint mods = Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT;
        if (on)
        {
            Native.RegisterHotKey(hwnd, HkAllow, mods, 0x59);  // Y
            Native.RegisterHotKey(hwnd, HkDeny, mods, 0x4E);   // N
            Native.RegisterHotKey(hwnd, HkOpen, mods, 0x0D);   // Enter
            Native.RegisterHotKey(hwnd, HkAway, mods, 0xBE);   // .
        }
        else foreach (var id in new[] { HkAllow, HkDeny, HkOpen, HkAway }) Native.UnregisterHotKey(hwnd, id);
    }

    IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg != Native.WM_HOTKEY) return IntPtr.Zero;
        handled = true;
        switch ((int)w)
        {
            case HkList: Toggle(); break;
            case HkAllow: Post(new JsonObject { ["type"] = "key", ["action"] = "allow" }); break;
            case HkDeny: Post(new JsonObject { ["type"] = "key", ["action"] = "deny" }); break;
            case HkOpen: Post(new JsonObject { ["type"] = "key", ["action"] = "open" }); break;
            case HkAway: Post(new JsonObject { ["type"] = "key", ["action"] = "away" }); break;
        }
        return IntPtr.Zero;
    }

    /// <summary>Top centre of the primary screen's work area.</summary>
    void Place(double w, double h)
    {
        var area = SystemParameters.WorkArea;
        Width = w; Height = h;
        Left = area.Left + (area.Width - w) / 2;
        Top = area.Top + 6;
        Clip(w, h);
    }

    /// <summary>Cuts the window to the pill's shape: fully round when it is a tab, 22 px corners when it is a card.
    /// A WebView2 window can't be transparent, so the shape comes from a window region.</summary>
    void Clip(double w, double h)
    {
        if (hwnd == IntPtr.Zero) return;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        int pw = (int)Math.Round(w * dpi.DpiScaleX), ph = (int)Math.Round(h * dpi.DpiScaleY);
        int corner = (int)Math.Round((h <= 40 ? h : 44) * dpi.DpiScaleX);
        var rgn = Native.CreateRoundRectRgn(0, 0, pw + 1, ph + 1, corner, corner);
        Native.SetWindowRgn(hwnd, rgn, true);   // Windows owns the region from here on
    }
}
