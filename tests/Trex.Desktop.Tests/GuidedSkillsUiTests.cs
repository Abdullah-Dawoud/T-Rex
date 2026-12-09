using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Skills;
using Trex.Core.Teams;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class GuidedSkillsUiTests
{
    [AvaloniaFact]
    public async Task Guided_install_returns_to_setup_and_attaches_without_granting_permissions()
    {
        var home = Path.Combine(Path.GetTempPath(), "guided-complete-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(home)); core.Settings.FirstRunComplete = true;
        core.Settings.EnabledAgents.Add("codex"); // Attachment is tested with an explicitly selected compatible fixture worker.
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        try
        {
            var flow = main.Page<SkillsPage>("skills").SetupSkillForTeamAsync("tirex-software-workflow", "software-builder");
            main.Dialogs.Close(0); // Review install.
            Assert.Contains(main.Dialogs.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text?.StartsWith("Install and globally enable") == true);
            main.Dialogs.Close(0); // Confirm the source and permission preview.
            for (var i = 0; i < 100 && !main.Dialogs.IsOpen && !flow.IsCompleted; i++) await Task.Delay(20);
            // The gate offers the scanner first and skipping is a second, separate step, so this fixture declines the download and
            // then accepts the unscanned install.
            Assert.Contains(main.Dialogs.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == "Review this skill before it installs?");
            main.Dialogs.Close(1); // Skip the scan: no download in this fixture.
            for (var i = 0; i < 100 && !main.Dialogs.IsOpen && !flow.IsCompleted; i++) await Task.Delay(20);
            Assert.Contains(main.Dialogs.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == "Install without a scan?");
            main.Dialogs.Close(0); // Accept the unscanned install for this bundled test fixture only.
            for (var i = 0; i < 100 && !main.Dialogs.IsOpen && !flow.IsCompleted; i++) await Task.Delay(20);
            Assert.False(flow.IsFaulted, flow.Exception?.ToString());
            var installed = Assert.Single(core.Skills.Installed());
            Assert.True(installed.Enabled);
            Assert.All(installed.PermissionChoices.Values, choice => Assert.Equal(PermissionChoice.AskEachTime, choice));
            Assert.False(workspace.Settings.TeamSkills.ContainsKey("software-builder"));
            var actions = main.Dialogs.GetLogicalDescendants().OfType<ComboBox>().Single();
            actions.SelectedIndex = 1; // Permissions is first; Validate and attach is second.
            main.Dialogs.Close(0);
            for (var i = 0; i < 100 && !main.Dialogs.IsOpen && !flow.IsCompleted; i++) await Task.Delay(20);
            Assert.Contains(installed.Id, workspace.Settings.TeamSkills["software-builder"]);
            main.Dialogs.Close(1);
            await flow.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(new SkillSetupService(core.Skills, workspace.Settings, workspace.SaveSettings).Inspect(installed.Id, "software-builder").Validated);
            var undo = main.Page<SkillsPage>("skills").SetupForTeamAsync(JobTeamCatalog.Get("software-builder")!);
            main.Dialogs.Close(2); // Review undo, not an immediate removal.
            main.Dialogs.GetLogicalDescendants().OfType<CheckBox>().Single().IsChecked = true;
            main.Dialogs.Close(0); await undo;
            Assert.Empty(core.Skills.Installed());
            Assert.Empty(workspace.Settings.TeamSkills["software-builder"]);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Optional_team_capabilities_start_unselected()
    {
        var home = Path.Combine(Path.GetTempPath(), "guided-optional-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(home)); core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        try
        {
            var team = JobTeamCatalog.All.First() with { Requirements = [new(RequirementKind.Skill, "tirex-software-workflow", "Optional", RequirementLevel.Optional, "Optional fixture")] };
            var flow = main.Page<SkillsPage>("skills").SetupForTeamAsync(team);
            Assert.False(main.Dialogs.GetLogicalDescendants().OfType<CheckBox>().Single().IsChecked);
            main.Dialogs.Close(0); await flow;
            Assert.Empty(core.Skills.Installed());
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Pausing_guided_preview_leaves_installation_and_team_choices_unchanged()
    {
        var home = Path.Combine(Path.GetTempPath(), "guided-preview-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(home)); core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        try
        {
            var page = main.Page<SkillsPage>("skills");
            var flow = page.SetupSkillForTeamAsync("tirex-software-workflow", "software-builder");
            Assert.True(main.Dialogs.IsOpen);
            Assert.Empty(core.Skills.Installed());
            main.Dialogs.Close(1);
            await flow;
            Assert.Empty(core.Skills.Installed());
            Assert.False(workspace.Settings.TeamSkills.ContainsKey("software-builder"));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Skills_exposes_guided_team_entry_points_and_shows_all_installed_skills()
    {
        var home = Path.Combine(Path.GetTempPath(), "guided-skills-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(home)); core.Settings.FirstRunComplete = true;
        var fixture = Path.Combine(home, "fixture-workflow");
        Directory.CreateDirectory(fixture);
        File.WriteAllText(Path.Combine(fixture, "SKILL.md"), "---\nname: Fixture workflow\ndescription: An installed instruction fixture.\n---\n# Review\n");
        core.Skills.AddFromFolder(fixture);
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        try
        {
            Assert.NotNull(typeof(SkillsPage).GetMethod("SetupForTeamAsync"));
            Assert.NotNull(typeof(SkillsPage).GetMethod("SetupSkillForTeamAsync"));
            var page = main.Page<SkillsPage>("skills");
            var controls = page.View.GetLogicalDescendants().OfType<TabControl>().Single().Items.OfType<TabItem>().ToList();
            var tabs = controls.Select(tab => tab.Header?.ToString()).ToList();
            Assert.Contains("Installed (1)", tabs);
            Assert.Contains("Available", tabs);
            Assert.Contains("Recommended", tabs);
            Assert.Contains("Needs setup", tabs);
            var installed = Assert.IsType<StackPanel>(controls.Single(tab => tab.Header?.ToString()?.StartsWith("Installed") == true).Content);
            Assert.Contains(installed.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == "Fixture workflow");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
