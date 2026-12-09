namespace Pebble.Core;

/// <summary>Where things live on Windows. PEBBLE_HOME overrides the user folder, for tests and trials.</summary>
public static class Paths
{
    public static string Home =>
        Environment.GetEnvironmentVariable("PEBBLE_HOME") is { Length: > 0 } h
            ? h : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>%APPDATA%, or Home\AppData\Roaming under PEBBLE_HOME.</summary>
    public static string AppData =>
        Environment.GetEnvironmentVariable("PEBBLE_HOME") is { Length: > 0 } h
            ? Path.Combine(h, "AppData", "Roaming") : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    /// <summary>Pebble's own folder: server.json (port + token), settings, logs.</summary>
    public static string Dir => Path.Combine(AppData, "Pebble");
    public static string ServerFile => Path.Combine(Dir, "server.json");
    public static string ClaudeSettings => Path.Combine(Home, ".claude", "settings.json");
    public static string ClaudeProjects => Path.Combine(Home, ".claude", "projects");

    /// <summary>GUESS: the Claude desktop app's list of Code sessions on Windows, mirroring
    /// ~/Library/Application Support/Claude/claude-code-sessions on the Mac. Needs checking on a real PC.</summary>
    public static string DesktopSessions => Path.Combine(AppData, "Claude", "claude-code-sessions");
}
