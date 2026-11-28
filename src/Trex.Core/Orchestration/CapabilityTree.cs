using System.Text.RegularExpressions;

namespace Trex.Core.Orchestration;

public enum ProviderKind { Skill, Mcp, Program }

/// <summary>Phase of a request in which a provider helps. Order is the order agents meet them.</summary>
public enum TreePhase { Research, Build, Verify, Deliver }

/// <summary>One thing T-Rex can equip: a skill, a connected tool (MCP) or a program on this computer.</summary>
public sealed record TreeProvider(ProviderKind Kind, string Id, TreePhase Phase);

/// <summary>A node of the capability tree. A child is visited only when its parent matched.</summary>
public sealed record CapabilityNode(string Path, string Title, Regex Trigger, IReadOnlyList<TreeProvider> Providers, IReadOnlyList<CapabilityNode> Children);

/// <summary>A provider the tree chose for a request, with the branch that chose it.</summary>
public sealed record EquipItem(TreeProvider Provider, string Path, string Reason);

/// <summary>
/// Hierarchical capability tree for Team · Auto (domain, then capability, then provider).
/// Patterns adapted from Hermes Agent (NousResearch): skills sit at the edge and are loaded by need,
/// never all at once; visibility depends on what the request needs; order is deterministic so the
/// prompt prefix stays stable; the footprint ladder prefers skill, then connected tool, then program.
/// The tree only decides. Installing, permissions and approvals stay with their existing owners.
/// </summary>
public static class CapabilityTree
{
    private static Regex Words(string pattern) => new($@"(?<![\w])(?:{pattern})(?![\w])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    private static TreeProvider Skill(string id, TreePhase phase) => new(ProviderKind.Skill, id, phase);
    private static TreeProvider Mcp(string id, TreePhase phase) => new(ProviderKind.Mcp, id, phase);
    private static TreeProvider Program(string id, TreePhase phase) => new(ProviderKind.Program, id, phase);

    public static readonly IReadOnlyList<CapabilityNode> Roots =
    [
        new("research", "Research and fact checking",
            Words(@"research|sources?|citations?|cite|evidence|fact-?check\w*|verify|verif\w+|look ?up|find out|latest|news|compare|investigat\w*|study|studies|youtube|video transcript|transcripts?"),
            [Skill("grounded-citations", TreePhase.Research)],
            [
                new("research/video", "Video and content research",
                    Words(@"youtube|video transcripts?|transcripts?|podcasts?|lectures?|talks?|captions?"),
                    [Mcp("youtube-transcript", TreePhase.Research)], []),
            ]),
        new("code", "Code and script execution",
            Words(@"scripts?|prototype|experiment|try (?:out|it)|feasib\w*|spike|proof of concept|poc|compare (?:approaches|options|libraries)|benchmark\w*|automate|automation"),
            [Skill("spike", TreePhase.Verify)], []),
        new("media", "Media and video assembly",
            Words(@"videos?|clips?|reels?|shorts?|tik-?tok|ffmpeg|render\w*|trim|transcode|convert (?:the |this )?(?:video|audio)|audio|gif|subtitles?|captions?|motion graphics?|animation|animate\w*|title cards?|storyboard"),
            [Program("program:ffmpeg", TreePhase.Build)],
            [
                new("media/compose", "HTML and motion-graphics video",
                    Words(@"html|motion graphics?|title cards?|animated|animation|animate\w*|website to video|gsap|composition|promo\w*"),
                    [Skill("hyperframes", TreePhase.Build)], []),
            ]),
    ];

    /// <summary>Every provider id named anywhere in the tree.</summary>
    public static IEnumerable<TreeProvider> AllProviders() => Flatten(Roots).SelectMany(node => node.Providers);

    public static bool Owns(string id) => AllProviders().Any(provider => provider.Kind != ProviderKind.Program && provider.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Walks the tree for one request. Chat never equips anything. A research tool is equipped only when the request
    /// names its subject (a child trigger such as YouTube is itself the need); a media program only when the team builds something.
    /// Result order is stable.
    /// </summary>
    public static IReadOnlyList<EquipItem> Traverse(RequestIntent intent, string context)
    {
        var result = new List<EquipItem>();
        if (intent.Kind == RequestKind.Chat) return result;
        void Visit(CapabilityNode node)
        {
            if (!Matches(node.Trigger, context)) return;
            foreach (var provider in node.Providers)
            {
                if (provider.Kind is ProviderKind.Program && intent.Kind != RequestKind.Build) continue;
                if (result.All(item => !item.Provider.Id.Equals(provider.Id, StringComparison.OrdinalIgnoreCase)))
                    result.Add(new(provider, node.Path, node.Title));
            }
            foreach (var child in node.Children) Visit(child);
        }
        foreach (var root in Roots) Visit(root);
        return result.OrderBy(item => item.Provider.Phase).ThenBy(item => item.Path, StringComparer.Ordinal).ToList();
    }

    /// <summary>True when the tree wants this skill for the request. Callers check <see cref="Owns"/> first.</summary>
    public static bool Wants(string skillId, RequestIntent intent, string context) =>
        Traverse(intent, context).Any(item => item.Provider.Kind != ProviderKind.Program && item.Provider.Id.Equals(skillId, StringComparison.OrdinalIgnoreCase));

    private static bool Matches(Regex trigger, string context)
    {
        try { return trigger.IsMatch(context); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    private static IEnumerable<CapabilityNode> Flatten(IEnumerable<CapabilityNode> nodes) =>
        nodes.SelectMany(node => new[] { node }.Concat(Flatten(node.Children)));
}
