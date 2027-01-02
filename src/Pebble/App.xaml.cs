using System.Windows;
using System.Windows.Threading;
using Pebble.Core;
using Forms = System.Windows.Forms;

namespace Pebble;

/// <summary>Starts everything: the hook server, the transcript watch, the pill at the top of the screen and the tray icon.</summary>
public partial class App : Application
{
    Mutex? single;
    HookServer? server;
    SessionStore? store;
    PillWindow? pill;
    Forms.NotifyIcon? tray;
    // Transcripts are read when Windows says one changed, at most every 5 seconds (hooks tell the urgent things at once).
    // The slow scan catches what Windows missed and ages "working" into "stopped".
    readonly DispatcherTimer scan = new() { Interval = TimeSpan.FromSeconds(5) };
    static readonly TimeSpan SlowScan = TimeSpan.FromSeconds(60);
    readonly ChangeWatcher transcripts = new(Paths.ClaudeProjects, "*.jsonl", int.MaxValue);   // helpers' too: they use tokens
    readonly ChangeWatcher desktopList = new(Paths.DesktopSessions, "local_*.json", 2);
    DateTime lastScan;
    bool refreshing, refreshAgain;

    static string IconPath => Path.Combine(AppContext.BaseDirectory, "pebble.ico");
    public static string HookExe => Path.Combine(AppContext.BaseDirectory, "pebble-hook.exe");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        WaitForPrevious(e.Args);
        DispatcherUnhandledException += (_, a) =>
        {
            a.Handled = true;
            if (!(IsRenderFailure(a.Exception) && Restart(a.Exception))) Report(a.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Report(a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) => { Log(a.Exception); a.SetObserved(); };
        single = new Mutex(true, @"Local\Pebble.single", out var first);
        if (!first) { Shutdown(); return; }

        store = new SessionStore { ShowBackground = ShowBackground };
        server = new HookServer { Alongside = store.IsDesktop };
        server.Start().Save(Paths.ServerFile);
        server.OnEvent += ev => Dispatcher.Invoke(() =>
        {
            var news = store.Apply(ev);
            Refresh();
            if (news && !store.Hides(ev.SessionId)) pill?.Announce(ev.SessionId, ev.Ask?.Id);
        });
        server.OnAbandoned += id => Dispatcher.Invoke(() => { store.Settle(id); Refresh(); });

        SetUpTray();
        OpenPill();
        scan.Tick += (_, _) =>
        {
            transcripts.Ensure(); desktopList.Ensure();
            var slow = DateTime.UtcNow - lastScan >= SlowScan;
            if (transcripts.Take() || slow) countAgain = true;
            if (countAgain | desktopList.Take()) Refresh();
        };
        transcripts.Ensure(); desktopList.Ensure();
        scan.Start();
        Refresh();
        StartCounting();
    }

    // ---------- usage: counted in the background, so the list never waits for it ----------
    readonly CancellationTokenSource closing = new();
    volatile UsageStore? usage;
    volatile UsageView spent = UsageView.None;
    volatile bool countAgain;

    public Prices Prices { get; private set; } = null!;
    public Alerts Alerts { get; } = new(Paths.AlertsFile);
    /// <summary>Counting gave up: there are no numbers until the next start.</summary>
    public bool CountFailed { get; private set; }

    /// <summary>The usage page's numbers. Null while the first count runs, or when counting failed.</summary>
    public async Task<UsageReport?> Report(int days)
    {
        if (usage is not { } u) return null;
        try { return await Task.Run(() => u.Report(DateOnly.FromDateTime(DateTime.Now), days)); }
        catch (Exception) when (closing.IsCancellationRequested) { return null; }
        catch (Exception e) { Log(e); CountFailed = true; return null; }
    }

    /// <summary>The first count reads every transcript there is, once. Later ones read what was added.</summary>
    void StartCounting()
    {
        Prices = new Prices(Paths.PricesFile);
        if (Prices.Problem is not null) Log(Prices.Problem);
        if (Alerts.Problem is not null) Log(Alerts.Problem);
        _ = Task.Run(() =>
        {
            var u = new UsageStore(Paths.ClaudeProjects, Paths.UsageFile, Prices);
            u.Update(closing.Token);
            usage = u;
        }).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully) Refresh();
            else if (t.IsFaulted) { CountFailed = true; Log(t.Exception); }   // everything else works without it
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void Count()
    {
        if (usage is not { } u) { countAgain = false; return; }   // not ready, or it failed
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (!countAgain && spent.Day == today) return;
        countAgain = false;
        try
        {
            if (u.Update(closing.Token) || spent.Day != today) spent = new(today, u.Day(today), u.Sessions());
        }
        catch (Exception) when (closing.IsCancellationRequested) { }   // Pebble is closing
        catch (Exception e) { usage = null; spent = UsageView.None; CountFailed = true; Log(e); }   // no usage until the next start, rather than an error every 5 seconds
    }

    // ---------- the pill: clear window if it works on this PC, else the opaque one ----------
    static string ClearTrial => Path.Combine(Paths.Dir, "clear-window-2.trying");
    static string ClearOff => Path.Combine(Paths.Dir, "clear-window-2.off");

    void OpenPill()
    {
        // A clear window that never got its page up last time (crash or hang) means this PC can't do it: use the opaque one.
        if (File.Exists(ClearTrial)) { Touch(ClearOff); TryDelete(ClearTrial); }
        var clear = !File.Exists(ClearOff) && Environment.GetEnvironmentVariable("PEBBLE_OPAQUE") is null;
        if (clear) Touch(ClearTrial);
        try
        {
            pill = new PillWindow(this, clear);
            pill.Show();
        }
        catch (Exception ex) when (clear)
        {
            Log(ex);
            UseOpaque(pill);
        }
    }

    public void WebStarted(PillWindow w) { if (w.Clear) TryDelete(ClearTrial); }

    public void WebFailed(PillWindow w, Exception ex)
    {
        Log(ex);
        if (w.Clear) UseOpaque(w);
        else Report(ex);
    }

    void UseOpaque(PillWindow? old)
    {
        Touch(ClearOff); TryDelete(ClearTrial);
        try { old?.Close(); } catch (Exception) { }
        pill = new PillWindow(this, false);
        pill.Show();
        Refresh();
    }

    int webCrashes;

    /// <summary>The interface's browser process died: give the pill a new window. After three times, leave it and say so.</summary>
    public void WebCrashed(PillWindow w, Exception ex)
    {
        if (w != pill) return;
        if (++webCrashes > 3) { Report(ex); return; }
        Log(ex);
        try { w.Close(); } catch (Exception) { }
        OpenPill();
        Refresh();
    }

    // ---------- WPF's drawing thread died: seen right after the PC wakes from sleep. Nothing in this process can draw
    // again, so a new Pebble takes over. ----------
    const int RenderThreadFailure = unchecked((int)0x88980406);   // UCEERR_RENDERTHREADFAILURE
    const int MaxRestarts = 3;
    static readonly DateTime started = DateTime.UtcNow;
    int restarts;
    bool restarting;

    static bool IsRenderFailure(Exception ex) => ex.HResult == RenderThreadFailure;

    /// <summary>"--after pid n": started by a Pebble that could not draw any more. Wait until it is gone.</summary>
    void WaitForPrevious(string[] args)
    {
        if (args.Length != 3 || args[0] != "--after" || !int.TryParse(args[1], out var pid) || !int.TryParse(args[2], out restarts)) return;
        try { using var old = System.Diagnostics.Process.GetProcessById(pid); old.WaitForExit(10_000); }
        catch (ArgumentException) { }   // gone already
    }

    /// <summary>False when it keeps failing: three restarts in a row, each within two minutes.</summary>
    bool Restart(Exception ex)
    {
        if (restarting) return true;    // the failure comes in bursts
        var count = DateTime.UtcNow - started < TimeSpan.FromMinutes(2) ? restarts + 1 : 1;
        if (count > MaxRestarts || Environment.ProcessPath is not { } exe) return false;
        restarting = true;
        Log(ex);
        TryDelete(ClearTrial);          // the clear window is not to blame
        try
        {
            System.Diagnostics.Process.Start(exe, ["--after", Environment.ProcessId.ToString(), count.ToString()]);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Log(e); restarting = false; return false; }
        CleanUp();
        Environment.Exit(0);
        return true;
    }

    // ---------- errors: written to %APPDATA%\Pebble\error.log, shown once ----------
    bool reported;

    static void Log(Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(Paths.Dir);
            File.AppendAllText(Path.Combine(Paths.Dir, "error.log"), $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n");
        }
        catch (Exception) { }
    }

    void Report(Exception? ex)
    {
        Log(ex);
        if (reported) return;
        reported = true;
        MessageBox.Show($"Pebble 遇到錯誤：{ex?.Message}\n\n詳細內容在 {Path.Combine(Paths.Dir, "error.log")}",
            "Pebble", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    static void Touch(string path) { try { Directory.CreateDirectory(Paths.Dir); File.WriteAllText(path, ""); } catch (Exception) { } }
    static void TryDelete(string path) { try { File.Delete(path); } catch (Exception) { } }

    static string QuietFile => Path.Combine(Paths.Dir, "quiet");

    /// <summary>Whether Pebble pops out now and then to say something. Off when %APPDATA%\Pebble\quiet exists.</summary>
    public static bool Chatty
    {
        get => !File.Exists(QuietFile);
        set { if (value) TryDelete(QuietFile); else Touch(QuietFile); }
    }

    static string BackgroundFile => Path.Combine(Paths.Dir, "show-background");

    /// <summary>Whether sessions started by programs are listed too. On when %APPDATA%\Pebble\show-background exists.</summary>
    public static bool ShowBackground
    {
        get => File.Exists(BackgroundFile);
        set { if (value) Touch(BackgroundFile); else TryDelete(BackgroundFile); }
    }

    static string HideUsageFile => Path.Combine(Paths.Dir, "hide-usage");

    /// <summary>Whether the pill shows what today used. Off when %APPDATA%\Pebble\hide-usage exists.</summary>
    public static bool UsageOnPill
    {
        get => !File.Exists(HideUsageFile);
        set { if (value) TryDelete(HideUsageFile); else Touch(HideUsageFile); }
    }

    public SessionStore Store => store!;
    public bool HooksInstalled => HookInstaller.IsInstalled(Paths.ClaudeSettings);

    public void Refresh()
    {
        if (store is null || pill is null) return;
        if (refreshing) { refreshAgain = true; return; }   // one scan at a time; this one runs right after
        refreshing = true;
        lastScan = DateTime.UtcNow;
        _ = Task.Run(() => { Count(); return store.Refresh(DateTimeOffset.Now); })
            .ContinueWith(t =>
            {
                refreshing = false;
                if (t.IsCompletedSuccessfully) pill.ShowSnapshot(t.Result, HooksInstalled, spent);
                else Log(t.Exception);
                if (refreshAgain) { refreshAgain = false; Refresh(); }
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Your answer from the pill. False when it came too late (answered in the app already).</summary>
    public bool Answer(string askId, string choice)
    {
        var ask = store?.FindAsk(askId);
        if (ask is null || server is null) return false;
        var ok = server.Answer(askId, ask.Reply(choice));
        store!.Settle(askId);
        Refresh();
        return ok;
    }

    /// <summary>Your answers to Claude's questions: each question's text to the label(s) you picked or what you typed.</summary>
    public bool AnswerQuestions(string askId, IDictionary<string, string> answers)
    {
        var ask = store?.FindAsk(askId);
        if (ask is null || server is null || ask.Kind != AskKind.Question) return false;
        var ok = server.Answer(askId, ask.ReplyAnswers(answers));
        store!.Settle(askId);
        Refresh();
        return ok;
    }

    public void SetHooks(bool on)
    {
        try
        {
            if (on) HookInstaller.Install(Paths.ClaudeSettings, HookExe);
            else HookInstaller.Uninstall(Paths.ClaudeSettings);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Pebble", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        Refresh();
    }

    /// <summary>A switch on the settings page.</summary>
    public void Set(string name, bool on)
    {
        switch (name)
        {
            case "hooks": SetHooks(on); return;
            case "chatty": Chatty = on; break;
            case "background": ShowBackground = on; store!.ShowBackground = on; break;
            case "usageOnPill": UsageOnPill = on; break;
            case "autostart": Autostart.Set(on); break;
            case "contextAlert": Alerts.SetContext(on); break;
        }
        Refresh();
    }

    void SetUpTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("顯示所有工作階段 (Ctrl+Alt+P)", null, (_, _) => pill?.Toggle());
        menu.Items.Add("用量", null, (_, _) => pill?.Open("usage"));
        menu.Items.Add("設定", null, (_, _) => pill?.Open("settings"));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("結束", null, (_, _) => Shutdown());
        tray = new Forms.NotifyIcon
        {
            Text = "Pebble",
            Icon = File.Exists(IconPath) ? new System.Drawing.Icon(IconPath) : System.Drawing.SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.MouseClick += (_, a) => { if (a.Button == Forms.MouseButtons.Left) pill?.Toggle(); };
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CleanUp();
        base.OnExit(e);
    }

    void CleanUp()
    {
        scan.Stop();
        closing.Cancel();
        transcripts.Dispose(); desktopList.Dispose();
        if (tray is not null) tray.Visible = false;
        if (server is not null)
        {
            server.Dispose();
            try { File.Delete(Paths.ServerFile); } catch (IOException) { }
        }
        tray?.Dispose();
        usage?.Dispose();
        single?.Dispose();
    }
}

/// <summary>What the interface shows of the usage: today's and each session's.</summary>
public sealed record UsageView(DateOnly Day, UsageSum Today, Dictionary<string, UsageSum> Sessions)
{
    public static readonly UsageView None = new(default, default, new());
}
