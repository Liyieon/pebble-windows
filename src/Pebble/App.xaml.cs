using System.Windows;
using System.Windows.Threading;
using Pebble.Core;
using Forms = System.Windows.Forms;

namespace Pebble;

/// <summary>Starts everything: the hook server, the transcript scan, the pill at the top of the screen and the tray icon.</summary>
public partial class App : Application
{
    Mutex? single;
    HookServer? server;
    SessionStore? store;
    PillWindow? pill;
    Forms.NotifyIcon? tray;
    readonly DispatcherTimer scan = new() { Interval = TimeSpan.FromSeconds(2) };

    static string IconPath => Path.Combine(AppContext.BaseDirectory, "pebble.ico");
    public static string HookExe => Path.Combine(AppContext.BaseDirectory, "pebble-hook.exe");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, a) => { Report(a.Exception); a.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Report(a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) => { Log(a.Exception); a.SetObserved(); };
        single = new Mutex(true, @"Local\Pebble.single", out var first);
        if (!first) { Shutdown(); return; }

        store = new SessionStore();
        server = new HookServer { Alongside = store.IsDesktop };
        server.Start().Save(Paths.ServerFile);
        server.OnEvent += ev => Dispatcher.Invoke(() =>
        {
            var news = store.Apply(ev);
            Refresh();
            if (news) pill?.Announce(ev.SessionId, ev.Ask?.Id);
        });
        server.OnAbandoned += id => Dispatcher.Invoke(() => { store.Settle(id); Refresh(); });

        SetUpTray();
        OpenPill();
        scan.Tick += (_, _) => Refresh();
        scan.Start();
        Refresh();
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

    public SessionStore Store => store!;
    public bool HooksInstalled => HookInstaller.IsInstalled(Paths.ClaudeSettings);

    public void Refresh()
    {
        if (store is null || pill is null) return;
        _ = Task.Run(() => store.Refresh(DateTimeOffset.Now))
            .ContinueWith(t => { if (t.IsCompletedSuccessfully) pill.ShowSnapshot(t.Result, HooksInstalled); },
                          TaskScheduler.FromCurrentSynchronizationContext());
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

    void SetUpTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("顯示所有工作階段 (Ctrl+Alt+P)", null, (_, _) => pill?.Toggle());
        var hooks = new Forms.ToolStripMenuItem("即時狀態（Claude Code hooks）") { CheckOnClick = false };
        hooks.Click += (_, _) => SetHooks(!HooksInstalled);
        menu.Items.Add(hooks);
        var chatty = new Forms.ToolStripMenuItem("讓 Pebble 偶爾說話");
        chatty.Click += (_, _) => { Chatty = !Chatty; pill?.SetChatty(Chatty); };
        menu.Items.Add(chatty);
        var auto = new Forms.ToolStripMenuItem("開機時啟動");
        auto.Click += (_, _) => Autostart.Set(!Autostart.IsOn);
        menu.Items.Add(auto);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("結束", null, (_, _) => Shutdown());
        menu.Opening += (_, _) => { hooks.Checked = HooksInstalled; auto.Checked = Autostart.IsOn; chatty.Checked = Chatty; };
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
        if (tray is not null) tray.Visible = false;
        if (server is not null)
        {
            server.Dispose();
            try { File.Delete(Paths.ServerFile); } catch (IOException) { }
        }
        tray?.Dispose();
        single?.Dispose();
        base.OnExit(e);
    }
}
