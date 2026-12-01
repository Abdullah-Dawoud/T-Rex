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
        var usable = installed.Where(skill => skill.DisabledReason.Length == 0).ToList();
        var result = usable.Where(skill => skill.Enabled && skill.Manifest.ExplicitInvocationOnly && Trex.Core.Skills.SkillManager.InvocationRequested(skill.Manifest, context))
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
}
