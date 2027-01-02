using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Pebble.Core;

/// <summary>The tokens one answer used, as Claude Code wrote them down.</summary>
public readonly record struct TokenCount(long Input, long Output, long CacheWrite5m, long CacheWrite1h, long CacheRead, long Searches = 0)
{
    public long Prompt => Input + CacheWrite5m + CacheWrite1h + CacheRead;
    public long Total => Prompt + Output;
}

/// <summary>What Anthropic's API charges, to estimate what usage is worth. A subscription is not billed by this.
/// The built-in list is prices.json; a file of the same shape in Pebble's folder replaces or adds models.</summary>
public sealed partial class Prices
{
    /// <summary>US dollars per million tokens. Writing to the cache costs 1.25 times the input price for 5 minutes, twice
    /// for an hour, reading from it a tenth unless CacheRead says otherwise. Fast: times this in fast mode. Long: times this when the prompt is longer than LongAbove.</summary>
    public sealed record Model([property: JsonRequired] double Input, [property: JsonRequired] double Output, double? CacheRead = null, double? Fast = null, long? LongAbove = null, double Long = 1, long Context = 200_000);

    sealed record PriceList(Dictionary<string, Model>? Models);

    const double PerSearch = 0.01, UsOnly = 1.1;
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    readonly Dictionary<string, Model> models = new();
    /// <summary>Changes when any price does.</summary>
    public string Version { get; }
    /// <summary>Why your own file was not used, if it wasn't.</summary>
    public Exception? Problem { get; }

    public Prices(string? ownFile = null)
    {
        using var s = typeof(Prices).Assembly.GetManifestResourceStream("prices.json")!;
        var text = new StreamReader(s, Encoding.UTF8).ReadToEnd();
        Add(text);
        try
        {
            if (ownFile is not null && File.Exists(ownFile))
            {
                var own = File.ReadAllText(ownFile);
                Add(own);
                text += own;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Problem = e; }
        Version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    void Add(string json)
    {
        foreach (var (name, m) in JsonSerializer.Deserialize<PriceList>(json, Json)?.Models ?? new())
            if (m is not null) models[name] = m;
    }

    [GeneratedRegex(@"(-\d{8})?(\[1m\])?$")] private static partial Regex Suffix();

    /// <summary>Null for a model the list does not have. A date or "[1m]" at the end of the name does not matter.</summary>
    public Model? Find(string? model) => model is null ? null : models.GetValueOrDefault(model) ?? models.GetValueOrDefault(Suffix().Replace(model, "", 1));

    /// <summary>US dollars, or null when there is no price to go by.</summary>
    public double? Cost(string model, TokenCount t, bool fast = false, bool usOnly = false)
    {
        if (Find(model) is not { } m || (fast && m.Fast is null)) return null;
        var times = (fast ? m.Fast!.Value : 1) * (usOnly ? UsOnly : 1) * (t.Prompt > m.LongAbove ? m.Long : 1);
        return times / 1e6 * (m.Input * (t.Input + 1.25 * t.CacheWrite5m + 2 * t.CacheWrite1h) + (m.CacheRead ?? m.Input / 10) * t.CacheRead + m.Output * t.Output)
            + PerSearch * t.Searches;
    }

    /// <summary>How many tokens fit in a conversation with this model. Older models have a 1M version whose name the
    /// transcript doesn't tell: more than the usual size means it is that one.</summary>
    public long Window(string? model, long used)
    {
        var size = Find(model)?.Context ?? 200_000;
        return used > size ? Math.Max(1_000_000, used) : size;
    }
}
