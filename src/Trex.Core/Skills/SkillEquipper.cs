using Trex.Core.Orchestration;

namespace Trex.Core.Skills;

/// <summary>A reviewed catalog entry the capability tree wants and this computer does not have yet.</summary>
public sealed record EquipCandidate(SkillManifest Manifest, string Reason);

/// <summary>
/// Turns a capability-tree traversal into the reviewed catalog entries to install. Pure decision code:
/// it installs nothing. The caller installs without a question under Full Access, or asks once with a checklist.
/// Only entries that pass catalog validation and whose runtimes exist on this computer are offered, so nothing
/// installs that cannot run.
/// </summary>
public static class SkillEquipper
{
    public static IReadOnlyList<EquipCandidate> Missing(IEnumerable<EquipItem> wanted, IEnumerable<InstalledSkill> installed, SkillCatalog catalog, SkillManager skills)
    {
        var have = installed.Where(skill => skill.DisabledReason.Length == 0).Select(skill => skill.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<EquipCandidate>();
        foreach (var item in wanted)
        {
            if (item.Provider.Kind == ProviderKind.Program || have.Contains(item.Provider.Id)) continue;
            var manifest = catalog.Skills.FirstOrDefault(skill => skill.Id.Equals(item.Provider.Id, StringComparison.OrdinalIgnoreCase));
            if (manifest is null || manifest.Trust is SkillTrust.Community or SkillTrust.Local) continue;
            if (SkillManager.ValidateManifest(manifest, fromCatalog: true).Count > 0) continue;
            if (skills.MissingTools(manifest).Count > 0) continue;
            if (result.All(entry => entry.Manifest.Id != manifest.Id)) result.Add(new(manifest, item.Reason));
        }
        return result;
    }
}
