using Trex.Core.Teams;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

internal static class TeamSelectionDialog
{
    /// <summary>
    /// What the picker shows when it opens: which alternative is in use, and which Teams are ticked. It reads <see cref="TeamChoice"/> rather
    /// than <see cref="DepartmentCustomization.Resolve"/>, because Resolve answers "which Team" and returns null for both Auto and General work,
    /// so opening on it showed nothing ticked and a dead button while the row outside the dialog said "Auto".
    /// </summary>
    internal readonly record struct OpeningTicks(bool Auto, bool NoTeam, string[] TeamIds, string? PresetName);

    internal static OpeningTicks OpeningSelection(TeamChoice choice, IReadOnlyList<JobTeam> catalog)
    {
        if (choice.IsAuto) return new OpeningTicks(true, false, [], null);
        var team = catalog.FirstOrDefault(item => string.Equals(item.Id, choice.TeamId, StringComparison.OrdinalIgnoreCase));
        if (team is null) return new OpeningTicks(false, choice.IsGeneral, [], null);
        var ids = team.ComponentTeamIds.Count == 0 ? [team.Id] : team.ComponentTeamIds.ToArray();
        return new OpeningTicks(false, false, ids, team.ComponentTeamIds.Count > 1 ? team.Name : null);
    }

    /// <summary>
    /// The primary Team after one is removed: the same one when it was not the primary, and the first team still chosen when it was. A
    /// selection is never left without a primary, because the composition is saved and read in that order and "first ticked" is not a rule
    /// anybody chose.
    /// </summary>
    internal static JobTeam? PrimaryAfterRemoving(JobTeam removed, JobTeam? primary, IReadOnlyList<JobTeam> remaining) =>
        primary is null || primary.Id == removed.Id ? remaining.FirstOrDefault() : primary;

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
        JobTeam? primary = null;
        var marks = new Dictionary<string, Button>(StringComparer.OrdinalIgnoreCase);
        foreach (var (team, check) in choices)
        {
            var mark = Kit.Button("Make primary", () => { primary = team; Refresh(); }, "chip", Icons.Check);
            AutomationProperties.SetName(mark, "Make " + team.Name + " the primary Team");
            marks[team.Id] = mark;
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true)
                {
                    selected.Add(team);
                    primary ??= team;
                    general.IsChecked = false;
                    auto.IsChecked = false;
                }
                else
                {
                    selected.Remove(team);
                    primary = PrimaryAfterRemoving(team, primary, selected);
                }
                Refresh();
            };
        }
        general.IsCheckedChanged += (_, _) =>
        {
            if (general.IsChecked != true) return;
            auto.IsChecked = false;
            foreach (var (_, check) in choices) check.IsChecked = false;
            selected.Clear();
            primary = null;
            Refresh();
        };
        auto.IsCheckedChanged += (_, _) =>
        {
            if (auto.IsChecked != true) return;
            general.IsChecked = false;
            foreach (var (_, check) in choices) check.IsChecked = false;
            selected.Clear();
            primary = null;
            Refresh();
        };

        void Refresh()
        {
            chips.Children.Clear();
            foreach (var team in selected)
            {
                var check = choices.First(item => item.Team.Id == team.Id).Check;
                var chip = Kit.Button(team.Name + (selected.Count > 1 && primary?.Id == team.Id ? " · Primary" : ""), () => check.IsChecked = false, "chip", Icons.Close);
                AutomationProperties.SetName(chip, "Remove " + team.Name);
                chips.Children.Add(chip);
            }
            foreach (var (team, check) in choices)
            {
                var mark = marks[team.Id];
                var isPrimary = check.IsChecked == true && primary?.Id == team.Id;
                mark.IsVisible = check.IsChecked == true;
                mark.Content = isPrimary ? "Primary" : "Make primary";
                mark.IsEnabled = !isPrimary;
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
            summary.Text = (selected.Count > 1 && primary is not null ? primary.Name + " is the primary Team: it resolves shared role and instruction conflicts. Existing permissions apply.\n" : "")
                + "Roles: " + string.Join(", ", roles) + "\nRecommended capabilities: " + string.Join(", ", tools);
        }

        var active = initial ?? DepartmentCustomization.Resolve(workspace.Settings, project);
        var ticks = active is not null
            ? new OpeningTicks(false, false, active.ComponentTeamIds.Count == 0 ? [active.Id] : [.. active.ComponentTeamIds], active.ComponentTeamIds.Count > 1 ? active.Name : null)
            : OpeningSelection(TeamChoice.For(workspace.Settings, project), catalog);
        if (ticks.PresetName is { Length: > 0 } preset) name.Text = preset;
        foreach (var id in ticks.TeamIds)
            if (choices.FirstOrDefault(item => item.Team.Id == id).Check is { } check) check.IsChecked = true;
        if (ticks.Auto) auto.IsChecked = true;
        else if (ticks.NoTeam) general.IsChecked = true;
        primary ??= selected.FirstOrDefault();
        Refresh();
        summary.Margin = new Thickness(0, 10, 0, 0);
        var rows = new List<Control> { general, auto };
        foreach (var (team, check) in choices)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Height = 32 };
            row.Children.Add(check);
            Grid.SetColumn(marks[team.Id], 1);
            row.Children.Add(marks[team.Id]);
            rows.Add(row);
        }
        // Eight whole rows: a row is never cut through its text by the scroll edge.
        var list = new ScrollViewer { Content = Kit.Column(2, [.. rows]), MaxHeight = 8 * 32 + 7 * 2 };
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
            Kit.Text("Choose a team, or several. The mark says which one leads. Or work without a team, or let T-Rex choose for each request.", "small"), chips,
            list, more, summary, name), ["Use this team", "Cancel"]);
        use = dialog.ActionButtons[0];
        Refresh();
        var result = await shown;
        if (!ReferenceEquals(project, workspace.Project)) return;
        if (result != 0) return;
        if (auto.IsChecked == true) { apply(AutoTeams.Marker); return; }
        if (general.IsChecked == true) { apply(null); return; }
        if (selected.Count == 0) return;
        // The primary Team goes first, because that is the order the composition is saved and read in.
        var ordered = primary is null ? selected.ToList() : selected.OrderBy(team => team.Id == primary.Id ? 0 : 1).ToList();
        var chosen = ordered.Count == 1 ? ordered[0] : DepartmentCustomization.SaveComposition(workspace.Settings, ordered,
            string.IsNullOrWhiteSpace(name.Text) ? string.Join(" + ", ordered.Select(team => team.Name)) : name.Text.Trim());
        apply(chosen);
    }
}
