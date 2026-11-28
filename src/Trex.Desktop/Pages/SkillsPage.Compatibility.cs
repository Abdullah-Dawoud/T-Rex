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
                rows.Children.Add(Kit.Text($"{adapter.Name}: {(compatible ? "Compatible format; not installed" : "Incompatible: provider restriction or missing instruction support")}", "small"));
            }
            else
            {
                var status = Workspace.Core.Skills.ProviderStatus(installed, adapter, attached);
                rows.Children.Add(Kit.Text($"{adapter.Name}: {(status.Available ? "Available" : status.Compatible ? "Needs setup" : "Incompatible")}. {status.Detail}", "small"));
            }
        }
        if (adapters.Length == 0) rows.Children.Add(Kit.Text("No enabled provider. Compatibility is checked against each adapter's declared capabilities.", "small"));
        rows.Children.Add(Kit.Text($"Installed: {installed is not null}; enabled: {installed?.Enabled == true}; attached to a team: {attached}. Supply is recorded at task dispatch; availability does not prove use.", "caption"));
        return rows;
    }
}
