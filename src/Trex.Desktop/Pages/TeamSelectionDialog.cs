using Trex.Core.Teams;
using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

internal static class TeamSelectionDialog
{
    public static async Task SelectAsync(Workspace workspace, DialogHost dialog, Action<JobTeam?> apply, JobTeam? initial = null)
    {
        var project = workspace.Project;
        var catalog = DepartmentCustomization.Catalog(workspace.Settings, project);
        var selected = new List<JobTeam>();
        var chips = Kit.Wrap();
        var summary = Kit.Text("", "small");
        summary.TextWrapping = TextWrapping.Wrap;
        var name = new TextBox { PlaceholderText = "Preset name (optional)", MaxLength = 100 };
        var use = Kit.Button("Use Team", () => dialog.Close(1), "primary", Icons.Check);
        var none = Kit.Button("No Team", () => dialog.Close(2), "subtle");
        var auto = Kit.Button(AutoTeams.Name, () => dialog.Close(3), "subtle", Icons.Team);
        AutomationProperties.SetName(auto, AutoTeams.Name);
        ToolTip.SetTip(auto, "T-Rex reads each request and combines the specialist Teams it needs. 3D is added only when you ask for it.");
        var choices = catalog.Select(team => (Team: team, Check: new CheckBox { Content = team.Name })).ToArray();
        foreach (var (team, check) in choices)
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true) selected.Add(team);
                else selected.Remove(team);
                Refresh();
            };

        void Refresh()
        {
            chips.Children.Clear();
            foreach (var team in selected)
            {
                var check = choices.First(item => item.Team.Id == team.Id).Check;
                var chip = Kit.Button(team.Name + (team == selected[0] && selected.Count > 1 ? " · Primary" : ""), () => check.IsChecked = false, "chip", Icons.Close);
                AutomationProperties.SetName(chip, "Remove " + team.Name);
                chips.Children.Add(chip);
            }
            use.IsEnabled = selected.Count > 0;
            use.Content = selected.Count > 1 ? "Combine Teams" : "Use Team";
            name.IsVisible = selected.Count > 1;
            if (selected.Count == 0) { summary.Text = "Select a Team, or choose No Team for general work."; return; }
            var roles = selected.SelectMany(team => team.Roles).Where(role => role.Enabled).DistinctBy(role => role.Id, StringComparer.OrdinalIgnoreCase).Select(role => role.Name).Take(6);
            var tools = selected.SelectMany(team => team.Requirements).Where(item => item.Kind is not (RequirementKind.Agent or RequirementKind.EditingAgent))
                .DistinctBy(item => (item.Kind, item.Id.ToLowerInvariant())).Select(item => item.Label).Take(8);
            summary.Text = (selected.Count > 1 ? selected[0].Name + " resolves shared role and instruction conflicts. Existing permissions apply.\n" : "")
                + "Roles: " + string.Join(", ", roles) + "\nRecommended capabilities: " + string.Join(", ", tools);
        }

        var active = initial ?? DepartmentCustomization.Resolve(workspace.Settings, project);
        if (active?.ComponentTeamIds.Count > 1) name.Text = active.Name;
        var preselect = active is null ? Array.Empty<string>() : active.ComponentTeamIds.Count == 0 ? [active.Id] : active.ComponentTeamIds;
        foreach (var id in preselect)
            if (choices.FirstOrDefault(item => item.Team.Id == id).Check is { } check) check.IsChecked = true;
        Refresh();
        var result = await dialog.ShowAsync("Select Teams", Kit.Column(10,
            Kit.Text("Choose one or more Teams. Select the primary Team first, or let T-Rex choose per request with Auto.", "small"), auto, chips,
            new ScrollViewer { Content = Kit.Column(2, choices.Select(item => (Control)item.Check).ToArray()), MaxHeight = 200 },
            summary, name, Kit.Wrap(use, none)), ["Cancel"], defaultIndex: -1);
        if (!ReferenceEquals(project, workspace.Project)) return;
        if (result == 2) { apply(null); return; }
        if (result == 3) { apply(AutoTeams.Marker); return; }
        if (result != 1 || selected.Count == 0) return;
        var chosen = selected.Count == 1 ? selected[0] : DepartmentCustomization.SaveComposition(workspace.Settings, selected,
            string.IsNullOrWhiteSpace(name.Text) ? string.Join(" + ", selected.Select(team => team.Name)) : name.Text.Trim());
        apply(chosen);
    }
}
