using Trex.Core.Settings;

namespace Trex.Core.Skills;

public sealed record SkillSetupResult(bool Installed, bool Enabled, bool Attached, bool Validated,
    bool PermittedWithoutApproval, string Detail);

/// <summary>Resumable profile-local setup using the existing registry and settings owner.</summary>
public sealed class SkillSetupService(SkillManager manager, TrexSettings settings, Action saveSettings, ReviewStagedSkill? review = null)
{
    public SkillSetupResult Inspect(string skillId, string teamId)
    {
        var installed = manager.Installed().FirstOrDefault(skill => skill.Id == skillId);
        if (installed is null) return new(false, false, false, false, false, "Needs install");
        var attached = settings.TeamSkills.GetValueOrDefault(teamId)?.Contains(skillId) == true;
        var state = manager.State(installed.Manifest, installed, settings.EnabledAgents);
        var valid = Validate(installed);
        var denied = installed.Manifest.Permissions.Any(permission => installed.PermissionChoices.GetValueOrDefault(permission, PermissionChoice.AskEachTime) == PermissionChoice.Deny);
        var permitted = installed.Manifest.Permissions.All(permission => installed.PermissionChoices.GetValueOrDefault(permission, PermissionChoice.AskEachTime) == PermissionChoice.AlwaysAllow);
        var detail = manager.SafeMode ? "Safe mode: skills cannot be used" : !valid ? "Needs repair: installed content failed validation"
            : state.Readiness != SkillReadiness.Ready ? SkillText.Readiness(state.Readiness) + ": " + state.Detail
            : denied ? "Needs permission: a requested operation is denied" : !attached ? "Enabled globally; not attached to this team"
            : !permitted ? "Attached; approval required when used" : installed.Manifest.Kind == SkillKind.Instructions ? "Instruction content validated; tool capabilities checked separately" : "Configured; connection and AI tests are separate checks";
        return new(true, installed.Enabled, attached, valid, permitted && !denied && !manager.SafeMode, detail);
    }

    public async Task<SkillSetupResult> ApplyAsync(string skillId, string teamId, bool enable, bool attach,
        IDictionary<SkillPermission, PermissionChoice>? approvedChoices, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(teamId)) throw new SkillException("Choose a team before attaching a skill.");
        var installed = manager.Installed().FirstOrDefault(skill => skill.Id == skillId);
        if (installed is null)
        {
            var manifest = manager.Catalog().Skills.FirstOrDefault(skill => skill.Id == skillId) ?? throw new SkillException("This skill is unavailable in the current catalog.");
            installed = await manager.InstallAsync(manifest, approvedChoices, null, cancellationToken, review);
        }
        cancellationToken.ThrowIfCancellationRequested();
        // Reusing an install never replaces permissions, secrets, or its version.
        if (enable && !installed.Enabled && installed.DisabledReason.Length == 0) manager.SetEnabled(skillId, true);
        installed = manager.Installed().First(skill => skill.Id == skillId);
        var state = manager.State(installed.Manifest, installed, settings.EnabledAgents);
        var denied = installed.Manifest.Permissions.Any(permission => installed.PermissionChoices.GetValueOrDefault(permission, PermissionChoice.AskEachTime) == PermissionChoice.Deny);
        if (attach && !manager.SafeMode && installed.Enabled && !denied && Validate(installed) && state.Readiness == SkillReadiness.Ready)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var previous = settings.TeamSkills.GetValueOrDefault(teamId);
            if (previous?.Contains(skillId) != true)
            {
                settings.TeamSkills[teamId] = [.. previous ?? [], skillId];
                try { saveSettings(); }
                catch
                {
                    if (previous is null) settings.TeamSkills.Remove(teamId);
                    else settings.TeamSkills[teamId] = previous;
                    throw;
                }
            }
        }
        return Inspect(skillId, teamId);
    }

    private bool Validate(InstalledSkill installed)
    {
        if (installed.DisabledReason.Length > 0 || SkillManager.ValidateManifest(installed.Manifest).Count > 0) return false;
        return manager.IntegrityProblem(installed) is null;
    }
}
