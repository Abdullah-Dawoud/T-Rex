using System.Text.RegularExpressions;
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
}

/// <summary>
/// The one place an agent looks when it lacks something: skills, connected tools, command-line tools and programs, those here and those T-Rex can
/// add. The agent says what it needs in its own words, before it plans or in the middle of the work, and gets a handful of answers, best first.
/// What is here already, light, free and right for this computer comes before what is large, paid or too heavy. Nothing here decides for the agent:
/// words in the person's message never start a tool.
/// </summary>
public static partial class AbilityFinder
{
    public const int Most = 6;

    private sealed record Candidate(Ability Ability, string Strong, string Middle, string Weak, double Worth);

    public static IReadOnlyList<Ability> Find(TrexCore core, string need, ComputerProfile computer, int most = Most) =>
        Rank(Candidates(core, computer), need, Math.Clamp(most, 1, Most));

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
                entry.Name + " " + entry.Id, entry.Category + " " + entry.Interfaces, entry.Description + " " + entry.Requirements, worth * Weight(fit, have)));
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

    private static IReadOnlyList<Ability> Rank(List<Candidate> all, string need, int most)
    {
        var words = Words(need).Where(word => !Common.Contains(word)).Distinct().ToList();
        if (words.Count == 0) return [];
        var read = all.Select(candidate => (candidate, strong: Words(candidate.Strong).ToHashSet(), middle: Words(candidate.Middle).ToHashSet(), weak: Words(candidate.Weak).ToHashSet())).ToList();
        // A word that half the library uses says little; one that three tools use says almost everything.
        var rare = words.ToDictionary(word => word, word => Math.Log((read.Count + 1d) / (1 + read.Count(item => Has(item.strong, word) || Has(item.middle, word) || Has(item.weak, word)))));
        return read.Select(item =>
            {
                var hits = words.Select(word => rare[word] * (Has(item.strong, word) ? 3 : Has(item.middle, word) ? 2 : Has(item.weak, word) ? 1 : 0)).ToList();
                var part = hits.Count(hit => hit > 0) / (double)words.Count;
                return item.candidate.Ability with { Score = hits.Sum() * (0.4 + part) * item.candidate.Worth };
            })
            .Where(ability => ability.Score > 0).OrderByDescending(ability => ability.Score).ThenBy(ability => ability.Id, StringComparer.Ordinal).ToList() is { Count: > 0 } found
            // What barely matches beside a clear answer only costs the agent reading time.
            ? found.Where(ability => ability.Score >= found[0].Score * 0.3).Take(most).ToList() : [];
    }

    /// <summary>"transcript" finds "transcripts" and "transcribe": the same beginning, as long as it is long enough to mean something.</summary>
    private static bool Has(HashSet<string> text, string word)
    {
        if (text.Contains(word)) return true;
        if (word.Length < 5) return word.Length >= 3 && text.Contains(word + "s");
        var stem = word[..Math.Max(4, word.Length - (word.Length > 7 ? 3 : 2))];
        return text.Any(other => other.Length <= word.Length + (word.Length > 7 ? 4 : 2) && other.StartsWith(stem, StringComparison.Ordinal));
    }

    private static IEnumerable<string> Words(string text) => Word().Matches(text.ToLowerInvariant()).Select(match => match.Value).Where(word => word.Length > 1);

    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "from", "with", "that", "this", "into", "out", "how", "what", "use", "using", "need", "want", "make", "get", "tool", "tools", "skill", "skills",
        "program", "a", "an", "of", "to", "in", "on", "is", "it", "or", "as", "by", "my", "me", "do", "can", "something", "some", "any", "please", "agent", "file", "files", "work",
    };

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
