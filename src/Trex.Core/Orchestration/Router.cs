using Trex.Core.Agents;
using Trex.Core.Settings;

namespace Trex.Core.Orchestration;

/// <summary>An agent taking part in one request, with what it may do.</summary>
public sealed record TeamMember(IAgentAdapter Adapter, string? Model, string? Effort, bool CanWrite, PrivacyKind Privacy)
{
    /// <summary>Optional model endpoint the agent is pointed at.</summary>
    public ProviderEndpoint? Provider { get; init; }
    public string ModelConfigurationProblem { get; init; } = "";
    /// <summary>
    /// Reasoning depth the user chose that this agent or model has no native setting for (low, medium, high or max).
    /// T-Rex states it as one short instruction in the prompt instead of refusing the choice.
    /// </summary>
    public string? PromptEffort { get; init; }
    internal string? SelectedModel { get; init; }
    /// <summary>Only used by agents whose <see cref="ModelSettingsSupport"/> accepts them.</summary>
    public double? Temperature { get; init; }
    public int? ContextWindow { get; init; }
    internal long? ReportedContextWindow { get; init; }
    internal long? ReportedMaxOutputTokens { get; init; }
    /// <summary>True/false from model metadata; null means provider did not report per-model support.</summary>
    public bool? VisionModel { get; init; }
    public string Id => Adapter.Id;
    public string Name => Adapter.Name;
    /// <summary>
    /// False when the user's "Read files" switch is off for this request (and Full Access does not turn it on): the agent is then started
    /// outside the project and is not given project-reading work. Set per request; true by default.
    /// </summary>
    public bool ProjectReadsAllowed { get; init; } = true;
    /// <summary>False when the chosen model reports that it cannot call tools, which leaves it text only.</summary>
    public bool ModelUsesTools { get; init; } = true;
    public bool CanReadFiles => Adapter.Capabilities.Contains(Capability.ReadFiles) && ProjectReadsAllowed && ModelUsesTools;
    /// <summary>
    /// True when T-Rex puts attachment and project text into the prompt. A local model reads only inside the project folder, so
    /// attachments stored elsewhere must still arrive as text.
    /// </summary>
    internal bool NeedsFilesInPrompt => !CanReadFiles || !Adapter.FollowsPlanningProtocol;
}

/// <summary>Historic run durations per agent, used by the "Fast" preset. Empty until T-Rex has run requests.</summary>
public interface IAgentStatistics
{
    double? MedianSeconds(string agentId);
}

/// <summary>Declared adapter fit, not proof of tool readiness, permission or successful execution.</summary>
public sealed record LeaderSelection(TeamMember? Member, IReadOnlyList<Capability> RequiredCapabilities,
    IReadOnlyList<Capability> MatchedCapabilities, IReadOnlyList<Capability> MissingCapabilities, string Explanation)
{
    public NeededCapability UnassessedNeeds { get; init; }
}

/// <summary>
/// Turns the routing preset into (a) the leader choice, (b) preference guidance
/// for the leader and (c) hard limits (for example "Local only" removes every
/// cloud agent).
/// </summary>
public sealed class Router(TrexSettings settings, IAgentStatistics? statistics = null)
{
    public static string Describe(RoutingPreset preset) => preset switch
    {
        RoutingPreset.Automatic => "T-Rex picks the leader and lets it assign each task to the best-suited agent.",
        RoutingPreset.Balanced => "Spreads execution tasks evenly across eligible agents.",
        RoutingPreset.Fast => "Prefers the agents that finished fastest in your past requests.",
        RoutingPreset.BestQuality => "Prefers agents in your quality order (Settings > Agents).",
        RoutingPreset.LowCost => "Prefers local and free agents; cloud agents only when needed.",
        RoutingPreset.LocalOnly => "Only agents that run on this computer. Nothing is sent to cloud services.",
        _ => "",
    };

    public static string Title(RoutingPreset preset) => preset switch
    {
        RoutingPreset.BestQuality => "Best quality",
        RoutingPreset.LowCost => "Low cost",
        RoutingPreset.LocalOnly => "Local only",
        _ => preset.ToString(),
    };

    /// <summary>Applies hard limits of the preset. Returns the members that may take part.</summary>
    public IReadOnlyList<TeamMember> Filter(IReadOnlyList<TeamMember> members, RoutingPreset preset) =>
        preset == RoutingPreset.LocalOnly ? members.Where(member => member.Privacy == PrivacyKind.Local).ToList() : members;

    public IReadOnlyList<TeamMember> Order(IReadOnlyList<TeamMember> members, RoutingPreset preset)
    {
        int QualityRank(TeamMember member)
        {
            var index = settings.QualityOrder.FindIndex(id => id.Equals(member.Id, StringComparison.OrdinalIgnoreCase));
            return index < 0 ? int.MaxValue : index;
        }
        return preset switch
        {
            RoutingPreset.Fast => members.OrderBy(member => statistics?.MedianSeconds(member.Id) ?? double.MaxValue).ThenBy(QualityRank).ToList(),
            RoutingPreset.LowCost => members.OrderBy(member => member.Privacy == PrivacyKind.Local ? 0 : 1).ThenBy(QualityRank).ToList(),
            _ => members.OrderBy(QualityRank).ToList(),
        };
    }

    /// <summary>Configured leader when it is in the team and able to plan; otherwise the first suitable member in preset order.</summary>
    public TeamMember? ChooseLeader(IReadOnlyList<TeamMember> members, RoutingPreset preset, string configuredLeader)
    {
        var planners = Filter(members, preset).Where(member => member.Adapter.Capabilities.Contains(Capability.Planning)).ToList();
        if (!configuredLeader.Equals("auto", StringComparison.OrdinalIgnoreCase))
            if (planners.FirstOrDefault(member => member.Id.Equals(configuredLeader, StringComparison.OrdinalIgnoreCase)) is { } chosen) return chosen;
        // A leader that can read the project verifies better; prefer those.
        return Order(planners, preset == RoutingPreset.Balanced ? RoutingPreset.BestQuality : preset)
            .OrderByDescending(member => member.Adapter.FollowsPlanningProtocol).ThenBy(member => member.CanReadFiles ? 0 : 1).FirstOrDefault();
    }

    /// <summary>Uses request capabilities before preset tie-breakers; an eligible explicit planner pin takes precedence.</summary>
    public TeamMember? ChooseLeader(IReadOnlyList<TeamMember> members, RoutingPreset preset, string configuredLeader, RequestIntent intent) =>
        ExplainLeader(members, preset, configuredLeader, intent).Member;

    public LeaderSelection ExplainLeader(IReadOnlyList<TeamMember> members, RoutingPreset preset, string configuredLeader, RequestIntent intent)
    {
        var required = CapabilitiesFor(intent.Needs).Prepend(Capability.Planning).Distinct().ToArray();
        var recommended = CapabilitiesFor(intent.Prefers).ToHashSet();
        if (intent.Has(NeededCapability.RunShell)) recommended.Add(Capability.Testing);
        if (intent.Has(NeededCapability.EditProject)) { recommended.Add(Capability.CodeReview); recommended.Add(Capability.Testing); }
        bool Supports(TeamMember member, Capability capability) => member.Adapter.Capabilities.Contains(capability)
            && (capability != Capability.WriteFiles || member.CanWrite && member.Adapter.CanWriteFiles)
            && (capability != Capability.Images || member.VisionModel != false && member.Adapter.ModelSettings.SupportsVision
                && member.Adapter.ImageTransport != ImageTransportKind.None);
        var planners = Filter(members, preset).Where(member => Supports(member, Capability.Planning)).ToList();
        var pinned = !configuredLeader.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? planners.FirstOrDefault(member => member.Id.Equals(configuredLeader, StringComparison.OrdinalIgnoreCase)) : null;
        var chosen = pinned ?? Order(planners, preset == RoutingPreset.Balanced ? RoutingPreset.BestQuality : preset)
            .OrderByDescending(member => member.Adapter.FollowsPlanningProtocol)
            .ThenBy(member => required.Count(capability => !Supports(member, capability)))
            .ThenByDescending(member => intent.Has(NeededCapability.ImageInput)
                && member.VisionModel is true ? 2 : member.VisionModel is null && member.Adapter.ImageTransport != ImageTransportKind.None ? 1 : 0)
            .ThenByDescending(member => recommended.Count(capability => Supports(member, capability)))
            .ThenByDescending(member => member.CanReadFiles).FirstOrDefault();
        var matched = chosen is null ? [] : required.Where(capability => Supports(chosen, capability)).ToArray();
        var missing = required.Except(matched).ToArray();
        var unassessed = intent.Needs & ~(NeededCapability.ReadProject | NeededCapability.EditProject | NeededCapability.RunShell
            | NeededCapability.Browser | NeededCapability.LocalWeb | NeededCapability.ExternalNetwork | NeededCapability.Mcp);
        var explanation = chosen is null ? "No eligible planning agent remains after routing limits."
            : $"{chosen.Name}: {(pinned is null ? "selected by declared capability fit, then routing preferences" : "user configured planner pin retained")}. "
                + $"Matched: {string.Join(", ", matched)}. "
                + (missing.Length == 0 ? "No declared capability gaps. " : $"Missing: {string.Join(", ", missing)}; delegate only to an eligible tool or agent, otherwise disclose the blocked work. ");
        if (unassessed != NeededCapability.None) explanation += $" Adapter declarations cannot assess: {unassessed}; check the existing tool gateway and authorization. ";
        explanation += " Adapter declarations do not prove tool readiness or grant permission. Browser/app control, external actions and destructive operations still require their existing capability and approval checks.";
        return new(chosen, required, matched, missing, explanation) { UnassessedNeeds = unassessed };
    }

    private static IEnumerable<Capability> CapabilitiesFor(NeededCapability needs)
    {
        if ((needs & (NeededCapability.ReadProject | NeededCapability.EditProject)) != 0) yield return Capability.ReadFiles;
        if ((needs & NeededCapability.EditProject) != 0) yield return Capability.WriteFiles;
        if ((needs & NeededCapability.RunShell) != 0) yield return Capability.RunCommands;
        if ((needs & (NeededCapability.Browser | NeededCapability.LocalWeb)) != 0) yield return Capability.Browser;
        if ((needs & NeededCapability.ExternalNetwork) != 0 && (needs & (NeededCapability.Browser | NeededCapability.LocalWeb)) == 0) yield return Capability.WebResearch;
        if ((needs & NeededCapability.Mcp) != 0) yield return Capability.Mcp;
        if ((needs & NeededCapability.ImageInput) != 0) yield return Capability.Images;
    }

    /// <summary>Preference guidance included in the leader prompt.</summary>
    public string Guidance(IReadOnlyList<TeamMember> members, RoutingPreset preset)
    {
        var ordered = Order(members, preset).Select(member => member.Name).ToList();
        return preset switch
        {
            RoutingPreset.Balanced => $"Spread tasks evenly across: {string.Join(", ", ordered)}.",
            RoutingPreset.Fast => $"Prefer faster agents, in this order: {string.Join(", ", ordered)}. Keep the plan short.",
            RoutingPreset.BestQuality => $"Prefer agents in this order: {string.Join(", ", ordered)}.",
            RoutingPreset.LowCost => $"Prefer local agents first ({string.Join(", ", members.Where(m => m.Privacy == PrivacyKind.Local).Select(m => m.Name).DefaultIfEmpty("none"))}); use cloud agents only when the task needs them.",
            RoutingPreset.LocalOnly => "Only local agents are available. Nothing may be sent to cloud services.",
            _ => "Assign each task to the agent best suited to it.",
        };
    }
}
