using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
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
    UsageView lastUsage = UsageView.None;
    const int HkList = 1, HkAllow = 2, HkDeny = 3, HkOpen = 4, HkAway = 5;
    bool askKeys;
    /// <summary>Clear window, so the character can sit over the panel's edge. False: the older opaque window cut to shape.</summary>
    public readonly bool Clear;
    readonly Func<CoreWebView2Environment, Task> ensureWeb;
    readonly Func<CoreWebView2?> coreWeb;

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public PillWindow(App app, bool clear)
    {
        this.app = app;
        Clear = clear;
        InitializeComponent();
        if (clear)
        {
            AllowsTransparency = true;
            Background = System.Windows.Media.Brushes.Transparent;
            var web = new WebView2CompositionControl { DefaultBackgroundColor = System.Drawing.Color.Transparent };
            ensureWeb = env => web.EnsureCoreWebView2Async(env);
            coreWeb = () => web.CoreWebView2;
            Content = web;
        }
        else
        {
            var web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x0F, 0x10, 0x13) };
            ensureWeb = env => web.EnsureCoreWebView2Async(env);
            coreWeb = () => web.CoreWebView2;
            Content = web;
        }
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
        Loaded += async (_, _) =>
        {
            try { await StartWeb(); }
            catch (Exception ex) { app.WebFailed(this, ex); }
        };
        Place(72, 54);
    }

    async Task StartWeb()
    {
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pebble", "WebView2");
        var env = await CoreWebView2Environment.CreateAsync(null, data);
        await ensureWeb(env);
        var core = coreWeb()!;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("PEBBLE_DEVTOOLS") is not null;
        core.SetVirtualHostNameToFolderMapping("pebble.local", Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.Deny);
        core.WebMessageReceived += (_, e) => { if (e.Source.StartsWith("https://pebble.local/")) OnMessage(e.WebMessageAsJson); };
        // The pill only ever shows its own page: no other site, no new windows, no downloads.
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://pebble.local/")) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.ProcessFailed += (_, e) =>
        {
            // Other kinds (the GPU process, for one) restart by themselves.
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) core.Reload();
            else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                ready = false;
                Dispatcher.BeginInvoke(() => app.WebCrashed(this, new Exception($"WebView2: {e.ProcessFailedKind}, {e.Reason}, exit code {e.ExitCode}")));
            }
        };
        core.NavigationCompleted += (_, _) => { ready = true; app.WebStarted(this); ShowSnapshot(last, lastHooks, lastUsage); };
        core.Navigate(Clear ? "https://pebble.local/index.html" : "https://pebble.local/index.html?opaque");
    }

    public void ShowSnapshot(List<Session> sessions, bool hooks, UsageView usage)
    {
        last = sessions; lastHooks = hooks; lastUsage = usage;
        if (!ready) return;
        var day = DateOnly.FromDateTime(DateTime.Now);
        var node = new JsonObject
        {
            ["type"] = "snapshot",
            ["now"] = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
            ["prefs"] = JsonSerializer.SerializeToNode(new
            {
                Hooks = hooks, App.Chatty, Background = App.ShowBackground, App.UsageOnPill, Autostart = Autostart.IsOn,
                ContextAlert = app.Alerts.Context, app.Alerts.Limit, app.Alerts.Unit,
            }, Json),
            ["share"] = app.Alerts.Share(usage.Today),
            ["alerts"] = JsonSerializer.SerializeToNode(app.Alerts.Pending(day, usage.Today, sessions, app.Prices.Window, DateTimeOffset.Now), Json),
            ["today"] = usage.Today.Tokens > 0 ? JsonSerializer.SerializeToNode(usage.Today, Json) : null,
            ["sessions"] = JsonSerializer.SerializeToNode(sessions.Take(40).Select(s => View(s, usage)), Json),
        };
        Post(node);
    }

    /// <summary>What the interface needs of a session, nothing more.</summary>
    object View(Session s, UsageView usage) => new
    {
        s.Id, s.Title, s.Project, s.Status, s.Step, s.LastUser, s.LastAssistant,
        Updated = s.Updated.ToUnixTimeMilliseconds(),
        Desktop = s.DesktopId is not null,
        Usage = usage.Sessions.TryGetValue(s.Id, out var used) ? used : (UsageSum?)null,
        Context = s.ContextTokens is { } c ? new { Tokens = c, Window = app.Prices.Window(s.Model, c) } : null,
        Ask = s.Ask is null ? null : new
        {
            s.Ask.Id, s.Ask.Kind, s.Ask.Title, s.Ask.Subject, s.Ask.Answerable,
            Options = s.Ask.Questions.Count == 1 && !s.Ask.Questions[0].MultiSelect ? s.Ask.Questions[0].Options : null,
            Questions = s.Ask.Questions.Select(q => new { q.Text, q.Header, q.Options, q.Notes, q.MultiSelect }),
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

    /// <summary>Opens "usage" or "settings".</summary>
    public void Open(string page)
    {
        Activate();
        Post(new JsonObject { ["type"] = "show", ["page"] = page });
    }

    async void SendReport(int days)
    {
        var r = await app.Report(days);
        Post(new JsonObject
        {
            ["type"] = "usage", ["days"] = days, ["failed"] = app.CountFailed,
            ["report"] = r is null ? null : JsonSerializer.SerializeToNode(new
            {
                r.Total, r.Projects, r.Models,
                Times = r.Times.Select(t => new { At = t.At.ToUnixTimeMilliseconds(), t.Sum.Tokens, t.Sum.Cost, t.Sum.Priced }),
            }, Json),
        });
    }

    void Post(JsonObject o)
    {
        if (ready) coreWeb()?.PostWebMessageAsJson(o.ToJsonString());
    }

    void OnMessage(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject m) return;
        string S(string k) => m[k]?.GetValue<string>() ?? "";
        switch (S("type"))
        {
            case "size":
                Place(m["w"]?.GetValue<double>() ?? 72, m["h"]?.GetValue<double>() ?? 54);
                break;
            case "answer":
                var ok = m["answers"] is JsonObject given
                    ? app.AnswerQuestions(S("askId"), given.Where(kv => kv.Value is JsonValue)
                        .ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<string>()))
                    : app.Answer(S("askId"), S("choice"));
                Post(new JsonObject { ["type"] = "answered", ["askId"] = S("askId"), ["ok"] = ok });
                break;
            case "open":
                if (app.Store.Rows.FirstOrDefault(s => s.Id == S("sessionId")) is { } row) Jumper.Open(row);
                break;
            case "prompt":
            {
                var target = app.Store.Rows.FirstOrDefault(s => s.Id == S("sessionId"));
                var (sent, note) = target is null ? (false, "找不到這個工作階段了。") : Jumper.Send(target, S("text"), S("via") != "terminal");
                Post(new JsonObject { ["type"] = "sent", ["ok"] = sent, ["note"] = note });
                break;
            }
            case "hooks":
                app.SetHooks(m["on"]?.GetValue<bool>() ?? true);
                break;
            case "usage":
                SendReport(Math.Clamp(m["days"]?.GetValue<int>() ?? 7, 1, 90));
                break;
            case "set":
                app.Set(S("name"), m["on"]?.GetValue<bool>() ?? false);
                break;
            case "limit":
                app.Alerts.SetLimit(m["value"]?.GetValue<double>() ?? 0, S("unit") == "tokens" ? LimitUnit.Tokens : LimitUnit.Usd);
                app.Refresh();
                break;
            case "told":
                app.Alerts.Told(S("key"), DateOnly.FromDateTime(DateTime.Now));
                break;
            case "askKeys":
                SetAskKeys(m["on"]?.GetValue<bool>() ?? false);
                break;
            case "ready":
                ShowSnapshot(last, lastHooks, lastUsage);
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
        Top = Clear ? area.Top : area.Top + 6;
        Clip(w, h);
    }

    /// <summary>Opaque window only: cut it to the panel's shape with a window region.</summary>
    void Clip(double w, double h)
    {
        if (Clear || hwnd == IntPtr.Zero) return;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        int pw = (int)Math.Round(w * dpi.DpiScaleX), ph = (int)Math.Round(h * dpi.DpiScaleY);
        int corner = (int)Math.Round((h <= 40 ? h : 44) * dpi.DpiScaleX);
        var rgn = Native.CreateRoundRectRgn(0, 0, pw + 1, ph + 1, corner, corner);
        Native.SetWindowRgn(hwnd, rgn, true);   // Windows owns the region from here on
    }
}
