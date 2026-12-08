using Trex.Core.Agents;
using Trex.Core.Skills;
using Trex.Desktop.Ui;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

public sealed partial class SkillsPage
{
    private Control ProviderCompatibility(SkillManifest manifest, InstalledSkill? installed)
    {
        var rows = Kit.Column(4);
        var adapters = Workspace.Settings.EnabledAgents.Select(id => Workspace.Core.Registry.Get(id)).OfType<IAgentAdapter>().ToArray();
        var attached = Workspace.Settings.TeamSkills.Values.Any(ids => ids.Contains(manifest.Id));
        foreach (var adapter in adapters)
        {
            if (installed is null)
            {
                var compatible = SkillManager.ProviderCompatible(manifest, adapter);
                rows.Children.Add(Kit.Text($"{adapter.Name}: {(compatible ? "can run this skill, but is not installed" : "cannot run this skill")}", "small"));
            }
            else
            {
                var status = Workspace.Core.Skills.ProviderStatus(installed, adapter, attached);
                rows.Children.Add(Kit.Text($"{adapter.Name}: {(status.Available ? "Available" : status.Compatible ? "Needs setup" : "Incompatible")}. {status.Detail}", "small"));
            }
        }
        if (adapters.Length == 0) rows.Children.Add(Kit.Text("No AI is enabled, so there is nothing to check this skill against yet.", "small"));
        rows.Children.Add(Kit.Text($"{(installed is null ? "Not installed" : installed.Enabled ? "Installed and on" : "Installed but switched off")} · {(attached ? "used by a team" : "not used by a team")}. Being available does not mean a task has used it yet.", "caption"));
        return rows;
    }
}
