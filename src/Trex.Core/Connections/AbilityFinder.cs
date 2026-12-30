using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Trex.Core.Integrations;
using Trex.Core.Platform;
using Trex.Core.Skills;

namespace Trex.Core.Connections;

/// <summary>
/// One thing an agent can work with, in the few words it needs to choose: what it does, whether it is here, what it costs in space and money,
/// whether it suits this computer, and the next step to use it.
/// </summary>
public sealed record Ability(string Id, string Name, string Kind, string What, string State, string Size, string Computer, string Cost, string Next)
{
    /// <summary>How well it answers the need; only for ordering.</summary>
    internal double Score { get; init; }

    /// <summary>For a tool of the free library: an editor's rating in its group. It is a view, not a test on this computer.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Rated { get; init; }
}

/// <summary>An example of free tools that do a whole job together, with how to get each.</summary>
public sealed record ReadyWorkflow(string Title, string Example, IReadOnlyDictionary<string, string> Get);

/// <summary>
/// The one place an agent looks when it lacks something: skills, connected tools, command-line tools and programs, those here and those T-Rex can
/// add, and the free tools of <see cref="ToolLibrary"/>. The agent says what it needs in its own words, before it plans or in the middle of the work, and gets a handful of answers, best first.
/// What is here already, light, free and right for this computer comes before what is large, paid or too heavy. Nothing here decides for the agent:
/// words in the person's message never start a tool.
/// </summary>
public static class AbilityFinder
{
    public const int Most = 6;

    /// <summary>How many different needs one question may hold.</summary>
    public const int MostNeeds = 8;

    /// <summary>Looking at every program on the disk takes about half a second, so what was seen serves the questions that follow it closely.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(20);

    private sealed record Candidate(Ability Ability, string Strong, string Middle, string Weak, double Worth, string Repository = "")
    {
        public Dictionary<string, double> Words { get; init; } = NeedMatcher.Read((Strong, 3), (Middle, 2), (Weak, 1.5));
    }

    private sealed record Seen(IReadOnlyList<Candidate> All, ComputerProfile Computer, long At);

    private static readonly ConditionalWeakTable<TrexCore, Seen> Last = new();

    public static IReadOnlyList<Ability> Find(TrexCore core, string need, ComputerProfile computer, int most = Most) =>
        Rank(All(core, computer), need, Math.Clamp(most, 1, Most));

    /// <summary>Several needs in one question, for work with several parts: fewer answers for each, and one call instead of many.</summary>
    public static IReadOnlyList<(string Need, IReadOnlyList<Ability> Found)> FindEach(TrexCore core, string needs, ComputerProfile computer)
    {
        var parts = needs.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).Take(MostNeeds).ToList();
        return parts.Select(need => (need, Find(core, need, computer, parts.Count == 1 ? Most : 3))).ToList();
    }

    /// <summary>
    /// The ready combination of free tools that fits a whole job, or null when none clearly does. Each tool comes with how to get it, so the
    /// agent needs no second question.
    /// </summary>
    public static ReadyWorkflow? Workflow(string need)
    {
        var terms = NeedMatcher.Terms(need);
        if (terms.Count == 0) return null;
        // At least two of the asked words, and a third of them all: one shared word such as "video" says nothing about the job.
        var best = Workflows.Value.Select(item => (item.Workflow, Hits: terms.Count(term => term.Any(item.Words.ContainsKey)))).MaxBy(item => item.Hits);
        if (best.Hits < 2 || best.Hits * 3 < terms.Count) return null;
        var steps = best.Workflow.Steps;
        var tools = ToolLibrary.All.Where(tool => tool.Name.Length > 2 && System.Text.RegularExpressions.Regex.IsMatch(steps, @"(?<![\w.-])" + System.Text.RegularExpressions.Regex.Escape(tool.Name) + @"(?![\w-]|\.\w)"))
            .DistinctBy(tool => tool.Name).ToDictionary(tool => tool.Name, ToolLibrary.Next);
        return new(best.Workflow.Title, steps, tools);
    }

    private static readonly Lazy<List<(LibraryWorkflow Workflow, Dictionary<string, double> Words)>> Workflows = new(() =>
        ToolLibrary.Workflows.Select(item => (item, NeedMatcher.Read((item.Title, 3), (item.Jobs, 3)))).ToList());

    /// <summary>After an install or a change in Tools, the next question looks again.</summary>
    public static void Forget(TrexCore core) => Last.Remove(core);

    private static IReadOnlyList<Candidate> All(TrexCore core, ComputerProfile computer)
    {
        if (Last.TryGetValue(core, out var seen) && seen.Computer == computer && Environment.TickCount64 - seen.At < Fresh.TotalMilliseconds) return seen.All;
        var own = Candidates(core, computer);
        Learn(own);
        var all = own.Concat(Library(own, Commands())).ToList();
        Last.AddOrUpdate(core, new(all, computer, Environment.TickCount64));
        return all;
    }

    private static List<Candidate> Candidates(TrexCore core, ComputerProfile computer)
    {
        var list = new List<Candidate>();
        var here = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
        var installed = core.Skills.Installed().ToDictionary(skill => skill.Id, StringComparer.OrdinalIgnoreCase);
        var programs = McpCatalog.Programs.SelectMany(program => program.Servers.Select(server => (server, program)))
            .ToLookup(pair => pair.server, pair => pair.program, StringComparer.OrdinalIgnoreCase);
        foreach (var manifest in core.Skills.Everything().Concat(installed.Values.Select(skill => skill.Manifest)).DistinctBy(manifest => manifest.Id, StringComparer.OrdinalIgnoreCase))
        {
            if (SkillManager.RemovedCapability(manifest.Id) || manifest.ExplicitInvocationOnly) continue;
            if (manifest.SupportedPlatforms.Count > 0 && !manifest.SupportedPlatforms.Contains(here, StringComparer.OrdinalIgnoreCase)) continue;
            var have = installed.GetValueOrDefault(manifest.Id);
            var fit = ToolFits.For(manifest, computer);
            var skill = manifest.Kind == SkillKind.Instructions;
            if (skill && have is null && manifest.Source is null) continue;
            var (state, next, worth) = (skill, have) switch
            {
                (true, { Enabled: true }) => ("ready", $"skill_load {manifest.Id}", 1.35),
                (false, { Enabled: true }) => ("connected", "its tools are in your tool list when they were given to this chat; connection_status says if it works", 1.35),
                (_, { }) => ("turned off by the person", "ask the person to turn it on", 0.5),
                (true, null) => ("not here", $"tool_install {manifest.Id}, then skill_load {manifest.Id}", 1.0),
                _ => ("not here", "suggest it to the person: they add it in Tools, and it works from the next message", 0.6),
            };
            var cost = SkillCosts.Of(manifest) switch
            {
                SkillCost.Paid => "paid" + Note(manifest), SkillCost.FreeTier => "free up to a limit" + Note(manifest), _ => "free",
            } + (have is null && manifest.Auth is not null ? ", needs an account" : "");
            if (have is null && (manifest.Auth is not null || SkillCosts.Of(manifest) == SkillCost.Paid)) worth *= 0.75;
            list.Add(new(new(manifest.Id, manifest.Name, skill ? "skill" : "connected tool", SkillBlurb.One(manifest.Guidance, manifest.Description), state,
                    have is null ? fit.SizeText : "", have is null ? Verdict(fit) : "", cost, next),
                manifest.Name + " " + manifest.Id + " " + string.Join(' ', manifest.Aliases),
                string.Join(' ', manifest.Categories.Concat(manifest.Capabilities).Concat(programs[manifest.Id].SelectMany(program => program.Keywords.Append(program.Name)))),
                manifest.Description + " " + manifest.Guidance, worth * Weight(fit, have is not null)));
        }
        foreach (var view in core.Integrations.Views())
        {
            var entry = view.Entry;
            var have = view.Status == IntegrationStatus.Installed;
            var fit = ToolFits.For(entry, computer);
            var use = entry.Executable.Length > 0 ? "run the command " + entry.Executable : entry.PythonModule.Length > 0 ? "python -c \"import " + entry.PythonModule + "\"" : entry.Interfaces;
            var (state, next, worth) = have ? ("ready", use, 1.35)
                : view.Status == IntegrationStatus.Installing ? ("installing", "tool_status " + entry.Id, 1.2)
                : entry.Install == IntegrationInstall.Command ? ("not here", $"tool_install {entry.Id}, then {use}", 1.0)
                : ("not here", "only the person can install it: " + entry.InstallUrl, 0.45);
            list.Add(new(new(entry.Id, entry.Name, "program", SkillBlurb.One(null, entry.Description), state, have ? "" : fit.SizeText, have ? "" : Verdict(fit),
                    entry.NeedsApiKey ? "needs an account or key" : "free", next),
                entry.Name + " " + entry.Id, entry.Category + " " + entry.Interfaces, entry.Description + " " + entry.Requirements, worth * Weight(fit, have), entry.Repository));
        }
        foreach (var tool in ProductionTools.Catalog)
        {
            var found = core.ProductionTools.Inspect(tool);
            var fit = ToolFits.For(tool, computer);
            var can = tool.Portable is not null && core.ProductionTools.IsCompatible(tool);
            var (state, next, worth) = found.Executable is { } path ? ("ready", "run " + path + ". " + tool.Recipe, 1.35)
                : can ? ("not here", "tool_install " + tool.Id, 1.0) : ("not here", "only the person can install it: " + tool.Source, 0.45);
            list.Add(new(new(tool.Id, tool.Name, "program", tool.Purpose, state, found.Executable is null ? fit.SizeText : "", found.Executable is null ? Verdict(fit) : "", "free", next),
                tool.Name + " " + tool.Id, "", tool.Purpose + " " + tool.Recipe, worth * Weight(fit, found.Executable is not null)));
        }
        return list;
    }

    private static string Note(SkillManifest manifest) => manifest.CostNote.Length > 0 ? " (" + SkillBlurb.One(null, manifest.CostNote) + ")" : "";

    private static string Verdict(ToolFit fit) => (fit.LevelText + ". " + fit.Reason + " " + fit.Lighter).Trim();

    /// <summary>Between two that do the job, the smaller one; what this computer can't run comes last.</summary>
    private static double Weight(ToolFit fit, bool here) => here ? 1 : fit.Level switch
    {
        FitLevel.TooHeavy or FitLevel.NoSpace => 0.3,
        FitLevel.Slow => 0.8,
        _ => (fit.Size?.Download ?? fit.Size?.Disk ?? 0) + fit.MoreOnFirstUse > 300_000_000 ? 0.85 : 1,
    };

    /// <summary>What T-Rex keeps itself is also found by the words the free library has for the same tool.</summary>
    private static void Learn(IReadOnlyList<Candidate> own)
    {
        var byName = own.SelectMany(item => new[] { item.Ability.Name, item.Ability.Id }.Distinct(StringComparer.OrdinalIgnoreCase).Select(name => (name, item)))
            .ToLookup(pair => pair.name, pair => pair.item, StringComparer.OrdinalIgnoreCase);
        var byRepository = own.Where(item => item.Repository.Length > 0).ToLookup(item => item.Repository, StringComparer.OrdinalIgnoreCase);
        foreach (var tool in ToolLibrary.All)
            foreach (var item in byName[tool.Name].Concat(byRepository[tool.Id]))
                foreach (var (word, weight) in LibraryWords.Value[tool.Id])
                    if (!item.Words.TryGetValue(word, out var known) || known < weight) item.Words[word] = weight;
    }

    /// <summary>The free tools T-Rex knows of but does not install itself: facts and the next step, for the agent to judge.</summary>
    private static IEnumerable<Candidate> Library(IReadOnlyList<Candidate> own, HashSet<string> commands)
    {
        // What T-Rex keeps itself is not offered a second time as a link.
        var known = own.SelectMany(item => new[] { item.Repository, item.Ability.Name, item.Ability.Id }).Where(text => text.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var tool in ToolLibrary.All)
        {
            if (known.Contains(tool.Id) || known.Contains(tool.Name)) continue;
            var here = tool.Kind == "c" && tool.Name.Length > 2 && commands.Contains(tool.Name);
            var worth = (tool.Rating switch { >= 5 => 1, 4 => 0.9, _ => 0.75 }) * (tool.Kind switch { "c" => 1, "g" or "w" => 0.9, _ => 0.85 }) * (tool.Flag == "stopped" ? 0.5 : 1);
            var ability = new Ability(tool.Id, tool.Name, tool.Kind switch { "c" => "command or code library", "g" => "program", "w" => "website or web app", "a" => "AI model", _ => "for agents" },
                tool.What + (tool.Flag == "stopped" ? " (its makers stopped developing it)" : ""), here ? "ready" : tool.Kind == "w" ? "online or self-hosted" : "not here",
                here || tool.Kind == "w" ? "" : "not measured", "", tool.License.Length > 0 ? "free, " + tool.License : "free to use, read its terms before commercial work",
                here ? "run " + tool.Name + " (guide: " + tool.Url + ")" : ToolLibrary.Next(tool))
            { Rated = $"{tool.Rating}/5 for {ToolLibrary.Sections.GetValueOrDefault(tool.Sections[0])?.Title ?? tool.Sections[0]}" };
            yield return new(ability, "", "", "", here ? worth * 1.35 : worth) { Words = LibraryWords.Value[tool.Id] };
        }
    }

    private static readonly Lazy<Dictionary<string, Dictionary<string, double>>> LibraryWords = new(() => ToolLibrary.All.ToDictionary(tool => tool.Id, tool =>
        NeedMatcher.Read((tool.Name, 3), (tool.Jobs, 3), (string.Join(' ', tool.Sections.Select(id => ToolLibrary.Sections.GetValueOrDefault(id)?.Title)), 1.6), (tool.What, 2),
            (tool.Topics, 1.8), (string.Join(' ', tool.Sections.Select(id => ToolLibrary.Sections.GetValueOrDefault(id)?.Jobs)), 0.7)), StringComparer.OrdinalIgnoreCase));

    /// <summary>Names of the commands on PATH, without the ones that come with Windows.</summary>
    private static HashSet<string> Commands()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var system = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (system.Length > 0 && folder.StartsWith(system, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder))
                    if (!OperatingSystem.IsWindows() || Path.GetExtension(file).ToLowerInvariant() is ".exe" or ".cmd" or ".bat") found.Add(OperatingSystem.IsWindows() ? Path.GetFileNameWithoutExtension(file) : Path.GetFileName(file));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { }
        }
        return found;
    }

    private static IReadOnlyList<Ability> Rank(IReadOnlyList<Candidate> all, string need, int most)
    {
        var terms = NeedMatcher.Terms(need);
        if (terms.Count == 0) return [];
        var score = NeedMatcher.Score(all.Select(candidate => candidate.Words).ToList(), terms);
        return all.Select((candidate, index) => candidate.Ability with { Score = score[index] * candidate.Worth })
            .Where(ability => ability.Score > 0).OrderByDescending(ability => ability.Score).ThenBy(ability => ability.Id, StringComparer.Ordinal).ToList() is { Count: > 0 } found
            // What barely matches beside a clear answer only costs the agent reading time.
            ? found.Where(ability => ability.Score >= found[0].Score * 0.4).Take(most).ToList() : [];
    }
}
