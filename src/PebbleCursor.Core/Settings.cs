using System.Text.Json;

namespace PebbleCursor.Core;

/// <summary>%APPDATA%\PebbleCursor\settings.json, separate from the Pebble app's folder.</summary>
public sealed class Settings
{
    public bool Shown { get; set; } = true;
    public double Size { get; set; } = 96;
    public double Pace { get; set; } = 1;
    public double Gap { get; set; } = 1;
    public bool Claude { get; set; } = true;
    public bool HideFullscreen { get; set; } = true;

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PebbleCursor");
    public static string File => Path.Combine(Dir, "settings.json");

    public static Settings Load(string path)
    {
        Settings s;
        try { s = JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(path)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { s = new(); }
        s.Size = Math.Clamp(s.Size, 56, 180); s.Pace = Math.Clamp(s.Pace, .4, 1.8); s.Gap = Math.Clamp(s.Gap, .7, 2);
        return s;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
