using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trex.Core.Skills;

/// <summary>One free tool T-Rex knows about but does not keep or install itself. Facts from its own page on the date in the file; the rating is an editor's view.</summary>
public sealed record LibraryTool
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("n")] public string Name { get; init; } = "";
    [JsonPropertyName("u")] public string Url { get; init; } = "";
    /// <summary>The groups it belongs to, by id; the first is its main one.</summary>
    [JsonPropertyName("s")] public IReadOnlyList<string> Sections { get; init; } = [];
    [JsonPropertyName("d")] public string What { get; init; } = "";
    /// <summary>The jobs it is known to do well, where its own description does not say them.</summary>
    [JsonPropertyName("j")] public string Jobs { get; init; } = "";
    [JsonPropertyName("t")] public string Topics { get; init; } = "";
    [JsonPropertyName("r")] public int Rating { get; init; }
    /// <summary>c: command line or code library, g: program with windows, w: website or self-hosted service, a: AI model, m: skill or MCP server for agents.</summary>
    [JsonPropertyName("k")] public string Kind { get; init; } = "";
    [JsonPropertyName("l")] public string License { get; init; } = "";
    /// <summary>A package command. pip and npm names were matched to the tool's own repository, winget names to its publisher.</summary>
    [JsonPropertyName("i")] public string Install { get; init; } = "";
    /// <summary>"stopped" when its makers closed it, "quiet" when it had no update for two years.</summary>
    [JsonPropertyName("f")] public string Flag { get; init; } = "";
}

/// <summary>Free tools that work well together for a whole job. An example: any part of it can be swapped.</summary>
public sealed record LibraryWorkflow([property: JsonPropertyName("title")] string Title, [property: JsonPropertyName("jobs")] string Jobs, [property: JsonPropertyName("steps")] string Steps);

public sealed record LibrarySection([property: JsonPropertyName("title")] string Title, [property: JsonPropertyName("jobs")] string Jobs);

/// <summary>The free tools beyond T-Rex's own catalog. It is only ever searched (<see cref="Connections.AbilityFinder"/>): it is never put in a prompt whole, and nothing in it is required of an agent.</summary>
public static class ToolLibrary
{
    private sealed record Library(string Checked, Dictionary<string, LibrarySection> Sections, List<LibraryTool> Tools);

    private static readonly Lazy<Library> File = new(() =>
    {
        using var stream = typeof(ToolLibrary).Assembly.GetManifestResourceStream("Trex.Core.Skills.tools-library.json");
        return stream is null ? new("", [], []) : JsonSerializer.Deserialize<Library>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new("", [], []);
    });
    private static readonly Lazy<Dictionary<string, LibraryTool>> ById = new(() => File.Value.Tools.ToDictionary(tool => tool.Id, StringComparer.OrdinalIgnoreCase));

    private sealed record WorkflowFile(List<LibraryWorkflow> Workflows);

    private static readonly Lazy<IReadOnlyList<LibraryWorkflow>> Combinations = new(() =>
    {
        using var stream = typeof(ToolLibrary).Assembly.GetManifestResourceStream("Trex.Core.Skills.workflows.json");
        return stream is null ? [] : JsonSerializer.Deserialize<WorkflowFile>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))?.Workflows ?? [];
    });

    public static IReadOnlyList<LibraryWorkflow> Workflows => Combinations.Value;
    public static string Checked => File.Value.Checked;
    public static IReadOnlyList<LibraryTool> All => File.Value.Tools;
    public static IReadOnlyDictionary<string, LibrarySection> Sections => File.Value.Sections;
    public static LibraryTool? Get(string id) => ById.Value.GetValueOrDefault(id);

    /// <summary>The next step to use it. T-Rex does not install these; an agent runs the command under the person's own permissions.</summary>
    public static string Next(LibraryTool tool) => tool.Kind switch
    {
        "w" => "open " + tool.Url,
        "m" => $"read {tool.Url}; a skill folder there can be asked for with install_request, a connected tool is added by the person in Tools",
        _ when tool.Install.Length > 0 && (OperatingSystem.IsWindows() || !tool.Install.StartsWith("winget", StringComparison.Ordinal)) => $"{tool.Install} (guide: {tool.Url})",
        _ => "its own page says how to get it: " + tool.Url,
    };
}
