using System.Security.Cryptography;
using System.Text.Json;

namespace Pebble.Core;

/// <summary>Where the app listens: a port on 127.0.0.1 and a secret the hook must send. Stands in for Perch's Unix socket.
/// Written to %APPDATA%\Pebble\server.json, which only this Windows user can read by default.</summary>
public sealed record ServerInfo(int Port, string Token, int Pid)
{
    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this));
    }

    public static ServerInfo? Load(string path)
    {
        try { return JsonSerializer.Deserialize<ServerInfo>(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}
