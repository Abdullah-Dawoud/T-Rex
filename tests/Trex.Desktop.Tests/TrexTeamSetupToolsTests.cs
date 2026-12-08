using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Team setup: install and dismiss in place, permanent choices, and "Review in Tools" landing on the exact tool.</summary>
public sealed class TrexTeamSetupToolsTests
{
    private static (TrexCore Core, Workspace Workspace, MainWindow Main, string Root) Start(string root)
    {
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        return (core, workspace, new MainWindow(workspace), root);
    }

    /// <summary>Makes T-Rex behave as if these commands were not installed, so a test never depends on what the developer machine has.</summary>
    private sealed class Hidden : IDisposable
    {
        private readonly string? _previous = Environment.GetEnvironmentVariable("TREX_HIDE_TOOLS");
        public Hidden(params string[] names) => Environment.SetEnvironmentVariable("TREX_HIDE_TOOLS", string.Join(',', names));
        public void Dispose() => Environment.SetEnvironmentVariable("TREX_HIDE_TOOLS", _previous);
    }

    private static Button? Find(Control root, string name) => root.GetLogicalDescendants().OfType<Button>().FirstOrDefault(item => AutomationProperties.GetName(item) == name);

    private static void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }

    [AvaloniaFact]
    public void Review_in_Tools_lands_on_the_exact_tool_card_with_its_details_open()
    {
        using var hidden = new Hidden("editly", "magick", "python", "remotion", "kino", "npm");
        var root = Path.Combine(Path.GetTempPath(), "team-deeplink-" + Guid.NewGuid().ToString("N"));
        var (core, workspace, main, _) = Start(root);
        try
        {
            var teams = main.Page<TeamsPage>("teams"); _ = teams.View;
            teams.OpenSetup("video-cinematography"); Dispatcher.UIThread.RunJobs();
            var review = Find(teams.View, "Review in Tools: Editly") ?? throw new Xunit.Sdk.XunitException("Editly is not suggested to the video team. Buttons: " + string.Join(" | ", teams.View.GetLogicalDescendants().OfType<Button>().Select(item => AutomationProperties.GetName(item)).Where(name => !string.IsNullOrEmpty(name))));
            Click(review);

            var tools = main.Page<ConnectionsPage>("connections");
            var grid = tools.View.GetLogicalDescendants().OfType<ResponsiveGrid>().Single();
            var card = Assert.Single(grid.Children.OfType<Border>());
            Assert.Equal("Selected tool card: Editly", AutomationProperties.GetName(card));
            Assert.Equal(2, card.BorderThickness.Left);
            // Discover is the selected tab (Editly is not installed), the search is focused on the tool, and its details are open.
            Assert.Contains(tools.View.GetLogicalDescendants().OfType<TextBox>(), box => box.Text == "Editly");
            Assert.Contains(card.GetLogicalDescendants().OfType<Button>(), item => AutomationProperties.GetName(item) == "Hide details: Editly" || AutomationProperties.GetName(item) == "Details: Editly");
            Assert.Contains(card.GetLogicalDescendants().OfType<TextBlock>(), text => (text.Text ?? "").StartsWith("License: MIT", StringComparison.Ordinal));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Not_for_me_hides_an_item_for_good_and_the_choice_survives_a_new_start_on_the_same_profile()
    {
        var root = Path.Combine(Path.GetTempPath(), "team-hide-" + Guid.NewGuid().ToString("N"));
        var (core, workspace, main, _) = Start(root);
        try
        {
            var teams = main.Page<TeamsPage>("teams"); _ = teams.View;
            teams.OpenSetup("graphic-design-photo"); Dispatcher.UIThread.RunJobs();
            Click(Find(teams.View, TeamsPage.NeverAskLabel + ": ComfyUI")!);
            Assert.Contains("graphic-design-photo/comfyui", workspace.Settings.HiddenRequirements);
            Assert.Null(Find(teams.View, TeamsPage.NeverAskLabel + ": ComfyUI"));
            Assert.Contains(teams.View.GetLogicalDescendants().OfType<Expander>(), item => item.Header?.ToString()?.StartsWith("Hidden or declined for this team", StringComparison.Ordinal) == true);
        }
        finally { main.Close(); workspace.Shutdown(); }

        // A new start (a new release uses the same profile folder) keeps the choice, and the row stays hidden.
        var (core2, workspace2, main2, _) = Start(root);
        try
        {
            Assert.Contains("graphic-design-photo/comfyui", core2.SettingsStore.Load().HiddenRequirements);
            var teams = main2.Page<TeamsPage>("teams"); _ = teams.View;
            teams.OpenSetup("graphic-design-photo"); Dispatcher.UIThread.RunJobs();
            Assert.Null(Find(teams.View, TeamsPage.NeverAskLabel + ": ComfyUI"));
        }
        finally { main2.Close(); workspace2.Shutdown(); }
    }

    [AvaloniaFact]
    public void Every_tool_T_Rex_can_install_shows_Install_in_the_team_row_never_a_guide()
    {
        using var hidden = new Hidden("editly", "magick", "python", "remotion", "kino", "npm");
        var root = Path.Combine(Path.GetTempPath(), "team-install-" + Guid.NewGuid().ToString("N"));
        var (core, workspace, main, _) = Start(root);
        try
        {
            var teams = main.Page<TeamsPage>("teams"); _ = teams.View;
            teams.OpenSetup("video-cinematography"); Dispatcher.UIThread.RunJobs();
            // Editly and Remotion install with npm, Kinocut with pip, the Remotion skills are downloaded and registered: all are one click.
            foreach (var name in new[] { "Editly", "Remotion", "Kinocut", "Remotion agent skills", "MoviePy", "ImageMagick" })
            {
                Assert.NotNull(Find(teams.View, "Install: " + name));
                Assert.NotNull(Find(teams.View, "Re-check: " + name));
            }
            Assert.Empty(teams.View.GetLogicalDescendants().OfType<Button>().Where(item => AutomationProperties.GetName(item) == "Install guide"));
            Assert.Equal(0, core.Integrations.Jobs.All().Count);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Auto_is_the_default_team_and_its_choice_is_offered_at_the_top_of_the_picker()
    {
        var root = Path.Combine(Path.GetTempPath(), "team-auto-" + Guid.NewGuid().ToString("N"));
        var (core, workspace, main, _) = Start(root);
        try
        {
            Assert.Equal(Trex.Core.Teams.AutoTeams.Id, workspace.Settings.ActiveJobTeam);
            var home = main.Page<HomePage>("home"); _ = home.View; Dispatcher.UIThread.RunJobs();
            Assert.Contains(home.View.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == "Team · " + Trex.Core.Teams.AutoTeams.Name);
            var teams = main.Page<TeamsPage>("teams"); _ = teams.View; Dispatcher.UIThread.RunJobs();
            Assert.Contains(teams.View.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == "In use: " + Trex.Core.Teams.AutoTeams.Name);
            // The team picker shows the same answer for a project that has not chosen a team.
            Assert.True(Trex.Core.Teams.AutoTeams.IsActive(workspace.Settings, null));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
