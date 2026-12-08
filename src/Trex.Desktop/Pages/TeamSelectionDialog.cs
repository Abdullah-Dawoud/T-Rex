using Trex.Core.Teams;
using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia;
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
        Button? use = null;
        // Two alternatives to a team are choices, not exits: they sit in the same list as the teams, so the dialog has one
        // button that commits what is selected and one that changes nothing.
        var general = new RadioButton { Content = "General work · no team. The agents you enabled still apply.", GroupName = "team-choice" };
        var auto = new RadioButton { Content = AutoTeams.Name, GroupName = "team-choice" };
        AutomationProperties.SetName(auto, AutoTeams.Name);
        AutomationProperties.SetName(general, "General work");
        ToolTip.SetTip(auto, "T-Rex reads each request and picks the teams it needs. 3D is added only when you ask for it.");
        var choices = catalog.Select(team => (Team: team, Check: new CheckBox { Content = team.Name })).ToArray();
        // Teams can be combined, so their boxes are square; the radios above are round. The shape tells which is which.
        foreach (var (_, check) in choices) check.Resources["ControlCornerRadius"] = new CornerRadius(4);
        foreach (var (team, check) in choices)
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true)
                {
                    selected.Add(team);
                    general.IsChecked = false;
                    auto.IsChecked = false;
                }
                else selected.Remove(team);
                Refresh();
            };
        general.IsCheckedChanged += (_, _) =>
        {
            if (general.IsChecked != true) return;
            auto.IsChecked = false;
            foreach (var (_, check) in choices) check.IsChecked = false;
            selected.Clear();
            Refresh();
        };
        auto.IsCheckedChanged += (_, _) =>
        {
            if (auto.IsChecked != true) return;
            general.IsChecked = false;
            foreach (var (_, check) in choices) check.IsChecked = false;
            selected.Clear();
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
            var hasChoice = selected.Count > 0 || general.IsChecked == true || auto.IsChecked == true;
            if (use is not null)
            {
                use.IsEnabled = hasChoice;
                if (use.Content is TextBlock label) label.Text = !hasChoice ? "Choose an option first" : selected.Count > 1 ? "Use these teams" : "Use this team";
            }
            name.IsVisible = selected.Count > 1;
            if (auto.IsChecked == true) { summary.Text = "T-Rex reads each request and picks the teams it needs. You can still choose a team instead."; return; }
            if (general.IsChecked == true) { summary.Text = "General work: no team roles or instructions. The agents you enabled still apply."; return; }
            if (selected.Count == 0) { summary.Text = "Choose a team, or choose General work to work without one."; return; }
            var roles = selected.SelectMany(team => team.Roles).Where(role => role.Enabled).DistinctBy(role => role.Id, StringComparer.OrdinalIgnoreCase).Select(role => role.Name).Take(6);
            var tools = selected.SelectMany(team => team.Requirements).Where(item => item.Kind is not (RequirementKind.Agent or RequirementKind.EditingAgent))
                .DistinctBy(item => (item.Kind, item.Id.ToLowerInvariant())).Select(item => item.Label).Take(8);
            summary.Text = (selected.Count > 1 ? selected[0].Name + " leads and settles overlapping roles and instructions. Your permissions still apply.\n" : "")
                + "Roles: " + string.Join(", ", roles) + "\nRecommended capabilities: " + string.Join(", ", tools);
        }

        var active = initial ?? DepartmentCustomization.Resolve(workspace.Settings, project);
        if (active?.ComponentTeamIds.Count > 1) name.Text = active.Name;
        var preselect = active is null ? Array.Empty<string>() : active.ComponentTeamIds.Count == 0 ? [active.Id] : active.ComponentTeamIds;
        foreach (var id in preselect)
            if (choices.FirstOrDefault(item => item.Team.Id == id).Check is { } check) check.IsChecked = true;
        if (Trex.Core.Teams.TeamChoice.For(workspace.Settings, project).IsAuto) auto.IsChecked = true;
        Refresh();
        summary.Margin = new Thickness(0, 10, 0, 0);
        // Eight whole rows: a row is never cut through its text by the scroll edge.
        var list = new ScrollViewer { Content = Kit.Column(2, [general, auto, .. choices.Select(item => (Control)item.Check)]), MaxHeight = 8 * 32 + 7 * 2 };
        // Every row is the same fixed height, so eight of them plus their gaps end exactly on a row edge.
        var total = choices.Length + 2;
        var more = Kit.Text("", "small");
        more.IsVisible = total > 8;
        void ShowMore()
        {
            var hidden = Math.Max(0, total - (int)Math.Floor((list.Offset.Y + 8 * 32 + 7 * 2 + 2) / 34));
            more.IsVisible = hidden > 0;
            more.Text = hidden == 1 ? "1 more below. Scroll to see it." : hidden + " more below. Scroll to see them.";
        }
        list.ScrollChanged += (_, _) => ShowMore();
        ShowMore();
        foreach (var row in list.GetLogicalDescendants().OfType<ToggleButton>()) row.Height = 32;
        var shown = dialog.ShowAsync("Choose a team", Kit.Column(10,
            Kit.Text("Choose a team, or several: the first one you pick leads. Or work without a team, or let T-Rex choose for each request.", "small"), chips,
            list, more, summary, name), ["Use this team", "Cancel"]);
        use = dialog.ActionButtons[0];
        Refresh();
        var result = await shown;
        if (!ReferenceEquals(project, workspace.Project)) return;
        if (result != 0) return;
        if (auto.IsChecked == true) { apply(AutoTeams.Marker); return; }
        if (general.IsChecked == true) { apply(null); return; }
        if (selected.Count == 0) return;
        var chosen = selected.Count == 1 ? selected[0] : DepartmentCustomization.SaveComposition(workspace.Settings, selected,
            string.IsNullOrWhiteSpace(name.Text) ? string.Join(" + ", selected.Select(team => team.Name)) : name.Text.Trim());
        apply(chosen);
    }
}
