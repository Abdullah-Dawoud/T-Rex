using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trex.Core.Spino;

/// <summary>Tokens one model used for Spino, as its provider reported them: today and in all.</summary>
public sealed record SpinoModelUsage(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("day")] string Day,
    [property: JsonPropertyName("requests_today")] long RequestsToday,
    [property: JsonPropertyName("input_today")] long InputToday,
    [property: JsonPropertyName("output_today")] long OutputToday,
    [property: JsonPropertyName("requests")] long Requests,
    [property: JsonPropertyName("input")] long Input,
    [property: JsonPropertyName("output")] long Output);

/// <summary>
/// What Spino's direct models used, counted from the token numbers each provider sends at the end of an answer (nothing is guessed).
/// Kept on this computer in one small file, so the model popup can show today's and all-time use.
/// </summary>
public static class SpinoUsage
{
    private static readonly object Gate = new();
    private static Dictionary<string, SpinoModelUsage>? _byModel;
    private static string? _file;

    /// <summary>Where the counts are kept (set once by the app; null keeps them in memory only).</summary>
    public static string? File
    {
        get => _file;
        set { lock (Gate) { _file = value; _byModel = null; } }
    }

    /// <summary>Adds one answer's tokens.</summary>
    public static void Add(string model, long input, long output, DateTimeOffset? at = null)
    {
        if (model.Length == 0 || input < 0 || output < 0) return;
        var day = (at ?? DateTimeOffset.Now).ToString("yyyy-MM-dd");
        lock (Gate)
        {
            var all = Load();
            var old = all.GetValueOrDefault(model) ?? new SpinoModelUsage(model, day, 0, 0, 0, 0, 0, 0);
            if (old.Day != day) old = old with { Day = day, RequestsToday = 0, InputToday = 0, OutputToday = 0 };
            all[model] = old with
            {
                RequestsToday = old.RequestsToday + 1, InputToday = old.InputToday + input, OutputToday = old.OutputToday + output,
                Requests = old.Requests + 1, Input = old.Input + input, Output = old.Output + output,
            };
            Save(all);
        }
    }

    /// <summary>One model's counts (today's are zero when it was last used on another day).</summary>
    public static SpinoModelUsage For(string model, DateTimeOffset? now = null)
    {
        var day = (now ?? DateTimeOffset.Now).ToString("yyyy-MM-dd");
        lock (Gate)
        {
            var found = Load().GetValueOrDefault(model) ?? new SpinoModelUsage(model, day, 0, 0, 0, 0, 0, 0);
            return found.Day == day ? found : found with { Day = day, RequestsToday = 0, InputToday = 0, OutputToday = 0 };
        }
    }

    private static Dictionary<string, SpinoModelUsage> Load()
    {
        if (_byModel is not null) return _byModel;
        _byModel = new(StringComparer.Ordinal);
        try
        {
            if (_file is { } file && System.IO.File.Exists(file)
                && JsonSerializer.Deserialize<List<SpinoModelUsage>>(System.IO.File.ReadAllText(file)) is { } list)
                foreach (var usage in list.Where(u => u.Model.Length > 0)) _byModel[usage.Model] = usage;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return _byModel;
    }

    private static void Save(Dictionary<string, SpinoModelUsage> all)
    {
        if (_file is not { } file) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + ".tmp";
            System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(all.Values.ToList()));
            System.IO.File.Move(temp, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
