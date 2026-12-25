namespace Trex.Core.Orchestration;

/// <summary>
/// Which skills a request can use. T-Rex does not guess from the wording of a request: the planning model chooses per task
/// from the candidates (see <see cref="CapabilityCandidateSet"/>). This type only does registration, enablement, project policy
/// and the user's explicit additions and removals.
/// </summary>
public static class SkillSelection
{
    /// <summary>Skills registered and enabled, with no restriction from the request text. These are what the model may choose from.</summary>
    /// <param name="projectSkills">Project policy: when not null, only these skills may be used.</param>
    public static IReadOnlyList<Trex.Core.Skills.InstalledSkill> Candidates(IEnumerable<Trex.Core.Skills.InstalledSkill> installed,
        IReadOnlyCollection<string>? projectSkills, IReadOnlyDictionary<string, bool>? overrides) =>
        installed.Where(skill => skill.Enabled && skill.DisabledReason.Length == 0)
            .Where(skill => projectSkills is null || projectSkills.Contains(skill.Id))
            .Where(skill => overrides is null || !overrides.TryGetValue(skill.Id, out var add) || add)
            .Where(skill => !skill.Manifest.ExplicitInvocationOnly)
            .ToList();

    /// <summary>
    /// Skills the user chose for this request: the ones added in the picker, and a skill the user invoked by its own command
    /// (for example "/caveman"). Only these go to every task. A removal takes a skill out of the candidates and out of this list.
    /// </summary>
    public static IReadOnlyList<string> Resolve(IEnumerable<Trex.Core.Skills.InstalledSkill> installed, string context, IReadOnlyDictionary<string, bool>? overrides)
    {
        var usable = installed.Where(skill => skill.Enabled && skill.DisabledReason.Length == 0).ToList();
        var result = usable.Where(skill => skill.Manifest.ExplicitInvocationOnly && Trex.Core.Skills.SkillManager.InvocationRequested(skill.Manifest, context))
            .Select(skill => skill.Id).ToList();
        if (overrides is null) return result;
        foreach (var (id, add) in overrides)
        {
            if (!add) result.Remove(id);
            else if (!result.Contains(id) && usable.Any(skill => skill.Id == id)) result.Add(id);
        }
        return result;
    }

    /// <summary>
    /// Team and department pins. They are shown to the planning model as suggestions and never limit or add anything.
    /// </summary>
    public static IReadOnlyCollection<string> Suggestions(IReadOnlyCollection<string>? teamPins) => teamPins ?? [];

    /// <summary>
    /// The library the planning model chooses from for one request, in every team mode (Auto with or without a matched team,
    /// General work, or a specific team). Before this existed the list was built only when Auto matched a team from the request's
    /// words, so a request that matched none (or any picked team) planned with an empty library and no skill ever reached an agent.
    /// </summary>
    /// <param name="permitted">Skill ids the user's permissions allow.</param>
    /// <param name="chosen">Skills the user already chose; they go to every task and are not candidates.</param>
    /// <param name="routedTools">Browser and computer tools the capability plan routes itself, after checking their own switches.</param>
    public static IReadOnlyList<Trex.Core.Skills.InstalledSkill> LibraryCandidates(IEnumerable<Trex.Core.Skills.InstalledSkill> installed,
        IReadOnlyCollection<string>? projectSkills, IReadOnlyDictionary<string, bool>? overrides, IReadOnlySet<string> permitted,
        IReadOnlyCollection<string> chosen, IReadOnlyCollection<string> routedTools) =>
        Candidates(installed, projectSkills, overrides)
            .Where(skill => permitted.Contains(skill.Id) && !chosen.Contains(skill.Id) && !routedTools.Contains(skill.Id, StringComparer.OrdinalIgnoreCase))
            .ToList();

    /// <summary>How a library entry is shown to the planning model: a connected tool or a skill, with when it fits.</summary>
    public static RegisteredCapability Describe(Trex.Core.Skills.InstalledSkill skill)
    {
        var manifest = skill.Manifest;
        // One plain sentence, the same everywhere the skill is listed; the skill's own file holds the rest.
        var description = Trex.Core.Skills.SkillBlurb.One(manifest.Guidance, manifest.Description);
        var kind = manifest.Kind == Trex.Core.Skills.SkillKind.Mcp || manifest.Mcp is not null ? CapabilityKind.Tool : CapabilityKind.Skill;
        return new(kind, skill.Id, manifest.Name, description);
    }

    /// <summary>
    /// Instruction skills in T-Rex's own catalog that are not installed yet and could be installed without an account: pinned, checksummed
    /// sources only, never one that runs only on request or that is already installed. With <paramref name="hostedTools"/>, hosted tool servers
    /// that need no account or key are candidates too; a server that starts a program on this computer never is. The planner sees them beside the installed library,
    /// so a skill that fits is not missed just because nobody installed it in advance.
    /// </summary>
    public static IReadOnlyList<Trex.Core.Skills.SkillManifest> InstallableFromCatalog(IEnumerable<Trex.Core.Skills.SkillManifest> catalog,
        IEnumerable<Trex.Core.Skills.InstalledSkill> installed, string platform, bool hostedTools = false)
    {
        var have = installed.Select(skill => skill.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return catalog.Where(manifest => (manifest.Kind == Trex.Core.Skills.SkillKind.Instructions ? manifest.Source is not null : hostedTools && IsOpenHostedTool(manifest))
                && manifest.Auth is null
                && !manifest.ExplicitInvocationOnly && !have.Contains(manifest.Id) && !Trex.Core.Skills.SkillManager.RemovedCapability(manifest.Id)
                && (manifest.SupportedPlatforms.Count == 0 || manifest.SupportedPlatforms.Contains(platform, StringComparer.OrdinalIgnoreCase)))
            .ToList();
    }

    private static bool IsOpenHostedTool(Trex.Core.Skills.SkillManifest manifest) =>
        manifest.Mcp is { Transport: "http", BearerSecret.Length: 0, SecretEnv.Count: 0, SecretHeaders.Count: 0 };

    /// <summary>A catalog skill as a candidate: its one-line description only, so a large catalog keeps the planning prompt short.</summary>
    public static RegisteredCapability DescribeCatalog(Trex.Core.Skills.SkillManifest manifest)
    {
        return new(CapabilityKind.Skill, manifest.Id, manifest.Name, Trex.Core.Skills.SkillBlurb.One(manifest.Guidance, manifest.Description) + " (Not installed yet: T-Rex installs it if chosen"
            + (manifest.Source is { } source ? ", " + Trex.Core.Downloads.PackageSize.Text(source.Files.Sum(file => file.Size) + source.ExtraFiles.Sum(file => file.Size)) : "") + ".)");
    }
}
