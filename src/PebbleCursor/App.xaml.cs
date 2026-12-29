using System.Windows;
using System.Windows.Threading;
using PebbleCursor.Core;
using Forms = System.Windows.Forms;

namespace PebbleCursor;

/// <summary>Pebble the cursor companion: its own program with its own settings, separate from the Pebble app.</summary>
public partial class App : Application
{
    Mutex? single;
    EventWaitHandle? knock;
    PetWindow? pet;
    SettingsWindow? panel;
    Forms.NotifyIcon? tray;
    ClaudeWatch? claude;
    bool looking, reported;
    readonly DispatcherTimer second = new() { Interval = TimeSpan.FromSeconds(1) };

    internal Settings Settings { get; private set; } = new();
    internal bool HotKeyWorks => pet?.HotKeyWorks == true;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 2 && e.Args[0] == "--sheet") { Shutdown(Sheet.Save(e.Args[1])); return; }
        DispatcherUnhandledException += (_, a) => { Report(a.Exception); a.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Report(a.ExceptionObject as Exception);

        // Started a second time: ask the running one to show its settings.
        knock = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PebbleCursor.knock");
        single = new Mutex(true, @"Local\PebbleCursor.single", out var first);
        if (!first) { knock.Set(); Shutdown(); return; }
        ThreadPool.RegisterWaitForSingleObject(knock, (_, _) => Dispatcher.BeginInvoke(OpenSettings), null, -1, false);

        var isNew = !File.Exists(Settings.File);
        Settings = Settings.Load(Settings.File);
        pet = new PetWindow(Settings);
        pet.HotKeyPressed += () => Show(!Settings.Shown);
        SetUpTray();
        second.Tick += (_, _) => { Decide(); LookAtClaude(); };
        second.Start();
        Decide();
        if (isNew) { Changed(); OpenSettings(); }
    }

    /// <summary>Turns Pebble on or off.</summary>
    internal void Show(bool on) { Settings.Shown = on; Changed(); }

    internal void Changed()
    {
        pet?.Apply(); Decide();
        if (!Settings.Claude) pet?.Pet.SetMood(Mood.Idle);
        try { Settings.Save(Settings.File); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log(ex.ToString()); }
    }

    void Decide() => pet?.Run(Settings.Shown && !(Settings.HideFullscreen && Native.Fullscreen));

    async void LookAtClaude()
    {
        if (!Settings.Claude || !Settings.Shown || looking) return;
        looking = true;
        try
        {
            claude ??= new ClaudeWatch();
            var mood = await Task.Run(() => claude.Look(DateTimeOffset.Now));
            // The happy jumps end by themselves; don't cut them short.
            if (Settings.Claude && !(pet!.Pet.Mood == Mood.Finished && mood == Mood.Idle)) pet.Pet.SetMood(mood);
        }
        catch (Exception ex) { Log(ex.ToString()); }
        finally { looking = false; }
    }

    void OpenSettings()
    {
        if (panel is null) { panel = new SettingsWindow(this); panel.Closed += (_, _) => panel = null; panel.Show(); }
        panel.Activate();
    }

    void SetUpTray()
    {
        var menu = new Forms.ContextMenuStrip();
        var shown = new Forms.ToolStripMenuItem(HotKeyWorks ? "顯示 Pebble (Ctrl+Alt+M)" : "顯示 Pebble");
        shown.Click += (_, _) => Show(!Settings.Shown);
        menu.Items.Add(shown);
        menu.Items.Add("設定…", null, (_, _) => OpenSettings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("結束", null, (_, _) => Shutdown());
        menu.Opening += (_, _) => { shown.Checked = Settings.Shown; shown.Text = HotKeyWorks ? "顯示 Pebble (Ctrl+Alt+M)" : "顯示 Pebble"; };
        using var icon = GetResourceStream(new Uri("pack://application:,,,/PebbleCursor;component/cursor.ico")).Stream;
        tray = new Forms.NotifyIcon { Text = "Pebble 游標", Icon = new System.Drawing.Icon(icon, Forms.SystemInformation.SmallIconSize), ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, a) => { if (a.Button == Forms.MouseButtons.Left) OpenSettings(); };
    }

    // ---------- errors: written to %APPDATA%\PebbleCursor\error.log, shown once ----------
    internal static void Log(string text)
    {
        try { Directory.CreateDirectory(Settings.Dir); File.AppendAllText(Path.Combine(Settings.Dir, "error.log"), $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {text}\r\n\r\n"); }
        catch (Exception) { }
    }

    void Report(Exception? ex)
    {
        if (reported) return;   // a drawing error would come back every frame
        reported = true; Log(ex?.ToString() ?? "unknown error");
        MessageBox.Show($"Pebble 游標遇到錯誤：{ex?.Message}\n\n詳細內容在 {Path.Combine(Settings.Dir, "error.log")}", "Pebble 游標", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        second.Stop(); pet?.Close();
        if (tray is not null) { tray.Visible = false; tray.Dispose(); }
        single?.Dispose(); knock?.Dispose();
        base.OnExit(e);
    }
}
