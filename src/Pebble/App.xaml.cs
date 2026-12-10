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

        pill = new PillWindow(this);
        pill.Show();
        SetUpTray();
        scan.Tick += (_, _) => Refresh();
        scan.Start();
        Refresh();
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
        var auto = new Forms.ToolStripMenuItem("開機時啟動");
        auto.Click += (_, _) => Autostart.Set(!Autostart.IsOn);
        menu.Items.Add(auto);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("結束", null, (_, _) => Shutdown());
        menu.Opening += (_, _) => { hooks.Checked = HooksInstalled; auto.Checked = Autostart.IsOn; };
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
