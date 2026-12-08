using Trex.Core.Agents;

namespace Trex.Core.Skills;

/// <summary>Availability is not evidence of dispatch or use. Attachments remain in team settings.</summary>
public sealed record SkillProviderStatus(string SkillId, string ProviderId, bool Installed, bool Enabled,
    bool AttachedToTeam, bool Compatible, bool Available, bool SuppliedToTask, bool UsageObserved, string Detail);

public sealed partial class SkillManager
{
    public static bool PolicyAllows(SkillManifest manifest, Trex.Core.Settings.PermissionSettings permissions,
        bool commandsAllowed, bool localOnly = false) =>
        (manifest.Kind != SkillKind.Mcp || permissions.McpTools)
        && manifest.Permissions.All(permission => PolicyAllows(permission, permissions, commandsAllowed, localOnly));

    public static bool PolicyAllows(SkillPermission permission, Trex.Core.Settings.PermissionSettings permissions,
        bool commandsAllowed, bool localOnly = false) => permission switch
    {
        SkillPermission.Network or SkillPermission.Github => permissions.Network && !localOnly,
        SkillPermission.Mcp => permissions.McpTools,
        SkillPermission.Browser => permissions.Browser,
        SkillPermission.ReadFiles => permissions.ReadFiles,
        SkillPermission.WriteFiles => permissions.WriteProject,
        SkillPermission.RunCommands or SkillPermission.Git => permissions.RunCommands && commandsAllowed,
        _ => Enum.IsDefined(permission),
    };
    public static bool ProviderCompatible(SkillManifest manifest, IAgentAdapter adapter) =>
        // MCP tools are normalized through T-Rex's gateway. Historical SupportedAgents
        // lists describe native MCP configuration support, not gateway access restrictions.
        manifest.Kind == SkillKind.Mcp || (manifest.SupportedAgents.Count == 0
            || manifest.SupportedAgents.Contains(adapter.Id, StringComparer.OrdinalIgnoreCase))
            && adapter.Capabilities.Contains(Capability.Skills);

    public SkillProviderStatus ProviderStatus(InstalledSkill skill, IAgentAdapter adapter, bool attachedToTeam = false,
        IReadOnlySet<string>? suppliedSkillIds = null)
    {
        var compatible = ProviderCompatible(skill.Manifest, adapter);
        var state = State(skill.Manifest, skill, [adapter.Id]);
        var permission = skill.Manifest.Permissions.All(p => skill.PermissionChoices.GetValueOrDefault(p, PermissionChoice.AskEachTime) == PermissionChoice.AlwaysAllow);
        var integrity = IntegrityProblem(skill);
        var available = !SafeMode && compatible && state.Readiness == SkillReadiness.Ready && permission && integrity is null;
        var detail = !compatible ? "This agent cannot run this skill. Either the skill is restricted by its manifest to other agents, or this agent does not read skill instructions."
            : SafeMode ? "Safe mode stops skills from running."
            : integrity is not null ? integrity
            : state.Readiness != SkillReadiness.Ready ? state.Detail.Length > 0 ? state.Detail : SkillText.Readiness(state.Readiness)
            : !permission ? "Compatible, but you have to allow its permissions before it can be used."
            : skill.Manifest.Kind == SkillKind.Mcp ? "Available: its calls go through T-Rex's permission check. The agent's own settings for it are left as they are."
            : "Available: T-Rex points the agent at the skill's installed file. T-Rex cannot see whether a task then uses it."
            ;
        return new(skill.Id, adapter.Id, true, skill.Enabled, attachedToTeam, compatible, available,
            suppliedSkillIds?.Contains(skill.Id) == true, false, detail);
    }

    /// <summary>Filter already-authorized candidates at dispatch; never grants permissions or installs per-provider copies.</summary>
    public ActiveSkills ForProvider(ActiveSkills active, IAgentAdapter adapter)
    {
        if (SafeMode) return new([], [], []);
        var installed = Installed().ToDictionary(skill => skill.Id, StringComparer.Ordinal);
        // A request approval does not override a later revocation. Keep explicit request
        // selection independent of automatic Enabled, but reject deny/unknown permission state.
        bool Allowed(string id) => installed.TryGetValue(id, out var skill) && skill.DisabledReason.Length == 0
            && skill.Manifest.Permissions.All(Enum.IsDefined)
            && skill.PermissionChoices.All(choice => Enum.IsDefined(choice.Key) && Enum.IsDefined(choice.Value) && choice.Value != PermissionChoice.Deny)
            && ProviderCompatible(skill.Manifest, adapter) && IntegrityProblem(skill) is null;
        return new(active.Instructions.Where(skill => Allowed(skill.Id)).ToArray(),
            active.McpServers.Where(server => Allowed(server.SkillId)).ToArray(),
            active.NeedApproval.Where(item => ProviderCompatible(item.Skill.Manifest, adapter)).ToArray());
    }

    public static bool MatchesSearch(SkillManifest skill, string query)
    {
        var fields = new[] { skill.Id, skill.Name, skill.Description, skill.Author, skill.Source?.Repository ?? "", skill.Homepage,
                skill.Mcp is not null ? "MCP tool" : "" }
            .Concat(skill.Categories).Concat(skill.Capabilities).Concat(skill.Tags).Concat(skill.Aliases).Concat(skill.Modes).ToArray();
        return query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(term => fields.Any(value => value.Contains(term, StringComparison.OrdinalIgnoreCase)));
    }

    public static bool InvocationRequested(SkillManifest skill, string context) => skill.InvocationCommand.Length > 1
        && System.Text.RegularExpressions.Regex.IsMatch(context,
            @"(?:^|\n)\s*" + System.Text.RegularExpressions.Regex.Escape(skill.InvocationCommand) + @"(?:\s|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Transparent filename heuristics only; no contents, models, provider calls or install side effects.</summary>
    public static bool RecommendedForProject(SkillManifest skill, IEnumerable<string> filenames)
    {
        var files = filenames.Take(128).ToArray();
        if (files.Length == 0) return false;
        var categories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (files.Any(file => Path.GetExtension(file).ToLowerInvariant() is ".sln" or ".slnx" or ".csproj" or ".py" or ".rs" or ".go"
            || file is "package.json" or "pyproject.toml" or "Cargo.toml")) categories.UnionWith(["Developer", "Testing", "Debugging"]);
        if (files.Any(file => Path.GetExtension(file).ToLowerInvariant() is ".csv" or ".xlsx" or ".parquet" or ".ipynb")) categories.Add("Data");
        if (files.Any(file => Path.GetExtension(file).ToLowerInvariant() is ".docx" or ".pdf" or ".pptx")) categories.Add("Documents");
        return skill.Categories.Any(categories.Contains) && (skill.Recommended || skill.Trust is SkillTrust.Verified or SkillTrust.Curated);
    }
}
