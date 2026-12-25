using System.Text.Json;
using Trex.Core.Connections;
using Trex.Core.Downloads;
using Trex.Core.Platform;
using Trex.Core.Skills;

namespace Trex.Core.Integrations;

/// <summary>How a tool goes with this computer, from best to worst.</summary>
public enum FitLevel { Good, Slow, NoSpace, TooHeavy }

/// <summary>
/// What a tool asks of a computer beyond its download: what it fetches on first use, the memory it needs, the graphics memory it is meant for,
/// whether it does nothing useful without a graphics card, and the lighter tool that does most of the same job.
/// </summary>
public sealed record ToolNeeds(long MoreOnFirstUse = 0, int Memory = 0, int GraphicsMemory = 0, bool GraphicsRequired = false, string Lighter = "", string LighterWhy = "");

/// <summary>The size and the verdict for one tool on one computer.</summary>
public sealed record ToolFit(PackageSize? Size, string Checked, long MoreOnFirstUse, FitLevel Level, string Reason, string Lighter)
{
    /// <summary>"63 MB download" or "120 MB download, then about 480 MB on first use"; says so when nobody published a size.</summary>
    public string SizeText => (Size?.Describe() is { Length: > 0 } text ? text : "Size not published")
        + (MoreOnFirstUse > 0 ? ", then about " + PackageSize.Text(MoreOnFirstUse) + " on first use" : "");

    public string LevelText => Level switch
    {
        FitLevel.Good => "Runs well here",
        FitLevel.Slow => "Works here, slowly",
        FitLevel.NoSpace => "Not enough free space",
        _ => "Too heavy for this computer",
    };

    /// <summary>"63 MB download · Runs well here" for a card. A tool nobody gave a size for, and that asks for nothing special, gets no verdict.</summary>
    public string Short => Size is null && Level == FitLevel.Good && MoreOnFirstUse == 0 ? SizeText : SizeText + " · " + LevelText;

    /// <summary>One line for a card or a dialog: the size, the verdict, the reason and the lighter way.</summary>
    public string Line => SizeText + ". " + LevelText + "." + (Reason.Length > 0 ? " " + Reason : "") + (Lighter.Length > 0 ? " " + Lighter : "");
}

/// <summary>
/// The size of everything T-Rex offers, and whether it suits this computer. The sizes were read from where each tool is downloaded
/// (tools/tool-sizes.py) for the exact version T-Rex installs, so they hold without the internet.
/// </summary>
public static class ToolFits
{
    private sealed record Known(PackageSize Size, string Checked);

    private const long MB = 1_000_000, GB = 1_000_000_000;
    private static readonly Lazy<IReadOnlyDictionary<string, Known>> Sizes = new(ReadSizes);

    /// <summary>Only tools that ask for more than an ordinary computer has, or fetch more after installing, are listed.</summary>
    private static readonly IReadOnlyDictionary<string, ToolNeeds> Needs = new Dictionary<string, ToolNeeds>(StringComparer.OrdinalIgnoreCase)
    {
        ["docling"] = new(MoreOnFirstUse: 500 * MB, Memory: 8, Lighter: "markitdown", LighterWhy: "reads ordinary PDF and office files"),
        ["faster-whisper"] = new(MoreOnFirstUse: 480 * MB, Memory: 4),
        ["comfyui"] = new(MoreOnFirstUse: 7 * GB, Memory: 16, GraphicsMemory: 6, GraphicsRequired: true, Lighter: "mcp:pollinations-mcp", LighterWhy: "makes pictures online and free, with nothing to download"),
        ["comfyui-mcp-server"] = new(Memory: 16, GraphicsMemory: 6, GraphicsRequired: true, Lighter: "mcp:pollinations-mcp", LighterWhy: "makes pictures online and free, with nothing to download"),
        ["voicestudio"] = new(MoreOnFirstUse: 3 * GB, Memory: 16, GraphicsMemory: 6, Lighter: "piper-tts", LighterWhy: "speaks on any computer"),
        ["kokoro"] = new(MoreOnFirstUse: 330 * MB, Memory: 8, Lighter: "piper-tts", LighterWhy: "speaks on any computer"),
        ["piper-tts"] = new(MoreOnFirstUse: 60 * MB),
        ["mistral-rs"] = new(MoreOnFirstUse: 5 * GB, Memory: 16, GraphicsMemory: 6, Lighter: "llmfit", LighterWhy: "says which models this computer can run"),
        ["openwhispr"] = new(MoreOnFirstUse: 500 * MB, Memory: 8, Lighter: "faster-whisper", LighterWhy: "does the same with a smaller model"),
        ["openmontage"] = new(Memory: 8, Lighter: "moviepy", LighterWhy: "cuts and joins clips"),
        ["remotion"] = new(MoreOnFirstUse: 150 * MB, Memory: 8, Lighter: "moviepy", LighterWhy: "cuts, joins and titles clips without a browser"),
        ["blender"] = new(Memory: 8, GraphicsMemory: 2),
        ["blender-mcp"] = new(Memory: 8, GraphicsMemory: 2),
        ["freecad"] = new(Memory: 8),
        ["chatwoot"] = new(MoreOnFirstUse: 3 * GB, Memory: 8),
        ["openproject"] = new(MoreOnFirstUse: 2 * GB, Memory: 8),
        ["cal-diy"] = new(MoreOnFirstUse: 2 * GB, Memory: 8),
        ["mcp:playwright-mcp"] = new(MoreOnFirstUse: 170 * MB),
    };

    public static ToolFit For(IntegrationEntry entry, ComputerProfile computer) => Judge(entry.Id, Size(entry.Id), computer);

    /// <summary>A skill's own files are listed with their sizes in the catalog; a hosted server downloads nothing.</summary>
    public static ToolFit For(SkillManifest manifest, ComputerProfile computer)
    {
        var files = manifest.Source is { } source ? source.Files.Sum(file => file.Size) + source.ExtraFiles.Sum(file => file.Size) : 0;
        Known? size = manifest.Mcp switch
        {
            { Transport: "http" } => new(new(0, 0), ""),
            { } => Size("mcp:" + manifest.Id),
            _ => files > 0 ? new(new(files, files), "") : null,
        };
        var fit = Judge(manifest.Mcp is null ? manifest.Id : "mcp:" + manifest.Id, size, computer);
        return fit;
    }

    public static ToolFit For(ProductionTool tool, ComputerProfile computer) =>
        Judge(tool.Id, tool.Portable is { } pin ? new(new(ProductionTools.DownloadBytes(pin), null), "") : null, computer);

    /// <summary>One of T-Rex's own optional extensions, by its id in Tools ("graphify").</summary>
    public static ToolFit ForExtension(string id, ComputerProfile computer) => Judge("extension:" + id, Size("extension:" + id), computer);

    internal static ToolFit JudgeSize(string id, PackageSize? size, ComputerProfile computer) => Judge(id, size is null ? null : new Known(size, ""), computer);

    private static ToolFit Judge(string id, Known? known, ComputerProfile computer)
    {
        var needs = Needs.GetValueOrDefault(id) ?? new ToolNeeds();
        var (level, reason) = Verdict(known?.Size, needs, computer);
        var lighter = level != FitLevel.Good && needs.Lighter.Length > 0
            ? $"Lighter: {NameOf(needs.Lighter)}{(Size(needs.Lighter)?.Size.Download is { } bytes and > 0 ? " (" + PackageSize.Text(bytes) + ")" : "")}, which {needs.LighterWhy}." : "";
        return new(known?.Size, known?.Checked ?? "", needs.MoreOnFirstUse, level, reason, lighter);
    }

    private static readonly Lazy<IReadOnlyDictionary<string, SkillManifest>> Skills = new(() =>
        SkillManager.BuiltInCatalog().Skills.DistinctBy(skill => skill.Id).ToDictionary(skill => skill.Id, StringComparer.OrdinalIgnoreCase));

    /// <summary>"Size: 29 KB. " for a skill in the catalog, or empty.</summary>
    internal static string SkillSizeText(string id) => Skills.Value.GetValueOrDefault(id)?.Source is { } source
        ? "Size: " + PackageSize.Text(source.Files.Sum(file => file.Size) + source.ExtraFiles.Sum(file => file.Size)) + ". " : "";

    /// <summary>The id of the lighter tool for an entry, when there is one.</summary>
    public static string LighterThan(string id) => Needs.GetValueOrDefault(id)?.Lighter ?? "";

    private static (FitLevel, string) Verdict(PackageSize? size, ToolNeeds needs, ComputerProfile computer)
    {
        // Installed files take several times their packed size; a program that says its own number is believed.
        var room = (size?.Disk ?? (size?.Download ?? 0) * 4) + needs.MoreOnFirstUse;
        if (computer.FreeDisk is { } free && room + 1 * GB > free)
            return (FitLevel.NoSpace, $"It takes about {PackageSize.Text(room)} and {PackageSize.Text(free)} is free.");
        var memory = Math.Round(computer.Memory / 1024d / 1024 / 1024);
        if (needs.Memory > 0 && memory < needs.Memory / 2d)
            return (FitLevel.TooHeavy, $"It is meant for {needs.Memory} GB of memory; this computer has {memory} GB.");
        var card = computer.BestCard;
        var graphics = (card?.Memory ?? 0) / 1024d / 1024 / 1024;
        if (needs.GraphicsRequired && graphics < needs.GraphicsMemory - 0.5)
            return (FitLevel.TooHeavy, $"It needs a graphics card with {needs.GraphicsMemory} GB; " + (card is { Memory: > 0 } ? $"{card.Name} has {graphics:0} GB." : "this computer has none."));
        if (needs.Memory > 0 && memory < needs.Memory - 1) return (FitLevel.Slow, $"It likes {needs.Memory} GB of memory; this computer has {memory} GB.");
        if (needs.GraphicsMemory > 0 && graphics < needs.GraphicsMemory - 0.5) return (FitLevel.Slow, "Without a strong graphics card it uses the processor.");
        return (FitLevel.Good, "");
    }

    private static string NameOf(string id) => IntegrationCatalog.Get(id)?.Name
        ?? (id.StartsWith("mcp:", StringComparison.Ordinal) ? McpCatalog.Skills().FirstOrDefault(skill => skill.Id == id[4..])?.Name : null) ?? id;

    private static Known? Size(string id) => Sizes.Value.GetValueOrDefault(id);

    private static IReadOnlyDictionary<string, Known> ReadSizes()
    {
        var sizes = new Dictionary<string, Known>(StringComparer.OrdinalIgnoreCase);
        using var stream = typeof(ToolFits).Assembly.GetManifestResourceStream("Trex.Core.Integrations.tool-sizes.json");
        if (stream is null) return sizes;
        using var document = JsonDocument.Parse(stream);
        foreach (var tool in document.RootElement.EnumerateObject())
        {
            long? Number(string name) => tool.Value.TryGetProperty(name, out var value) && value.TryGetInt64(out var bytes) ? bytes : null;
            sizes[tool.Name] = new(new(Number("download"), Number("disk")), tool.Value.TryGetProperty("checked", out var day) ? day.GetString() ?? "" : "");
        }
        return sizes;
    }
}
