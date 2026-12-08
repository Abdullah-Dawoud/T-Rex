using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TirexOnboardingTests
{
    [AvaloniaFact]
    public void Discovery_updates_do_not_replace_agent_controls_or_restore_unchecked_choices()
    {
        var (workspace, main) = Create();
        var view = new OnboardingView(main, () => { });
        var host = new Window { Content = view, Width = 900, Height = 800 }; host.Show();
        try
        {
            Click(host, "Get started"); Click(host, "Skip for now");
            var checkbox = Assert.Single(host.GetVisualDescendants().OfType<CheckBox>());
            checkbox.IsChecked = false;
            var scanEvent = (Action?)typeof(Workspace).GetField("ScanChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(workspace);
            scanEvent?.Invoke();
            Assert.Same(checkbox, Assert.Single(host.GetVisualDescendants().OfType<CheckBox>()));
            Assert.False(checkbox.IsChecked);
            Click(host, "Continue");
            Assert.DoesNotContain("codex", workspace.Settings.EnabledAgents);
            Assert.Contains("existing-agent", workspace.Settings.EnabledAgents);
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Setup_is_project_first_and_every_optional_step_can_be_skipped()
    {
        var (workspace, main) = Create();
        var completed = 0;
        var view = new OnboardingView(main, () => completed++);
        var host = new Window { Content = view, Width = 900, Height = 800 }; host.Show();
        try
        {
            AssertText(host, "Welcome to T-Rex");
            Click(host, "Get started");
            AssertText(host, "Choose a project");
            AssertButton(host, "Open project folder");
            Click(host, "Skip for now");
            AssertText(host, "Connect AI");
            Click(host, "Skip for now");
            AssertText(host, "Add tools and history");
            Click(host, "Skip for now");
            AssertText(host, "Ready to ask T-Rex");
            Click(host, "Ask T-Rex");
            Assert.Equal(1, completed);
            Assert.True(workspace.Settings.FirstRunComplete);
            Assert.Equal(new[] { "existing-agent" }, workspace.Settings.EnabledAgents);
            Assert.Equal("research-lab", workspace.Settings.ActiveJobTeam);
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaTheory]
    [InlineData("Add tools", "connections")]
    [InlineData("Import AI history", "memory")]
    public void Optional_setup_finishes_before_opening_the_existing_page(string action, string page)
    {
        var (workspace, main) = Create();
        var completed = 0;
        var view = new OnboardingView(main, () => completed++);
        var host = new Window { Content = view, Width = 900, Height = 800 }; host.Show();
        try
        {
            Click(host, "Get started");
            Click(host, "Skip for now");
            Click(host, "Skip for now");
            Click(host, action);
            Assert.Equal(1, completed);
            Assert.True(workspace.Settings.FirstRunComplete);
            Assert.Equal(page, workspace.State.LastPage);
            Assert.Equal(new[] { "existing-agent" }, workspace.Settings.EnabledAgents);
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Skip_setup_preserves_existing_project_and_preferences()
    {
        var (workspace, main) = Create();
        var project = workspace.Project;
        var completed = 0;
        var host = new Window { Content = new OnboardingView(main, () => completed++), Width = 900, Height = 800 }; host.Show();
        try
        {
            Click(host, "Skip setup");
            Assert.Equal(1, completed);
            Assert.Same(project, workspace.Project);
            Assert.Equal(new[] { "existing-agent" }, workspace.Settings.EnabledAgents);
            Assert.Equal("research-lab", workspace.Settings.ActiveJobTeam);
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void The_welcome_step_has_one_way_in_and_the_first_task_is_a_link_on_the_last_step()
    {
        var (workspace, main) = Create();
        var view = new OnboardingView(main, () => { });
        var host = new Window { Content = view, Width = 900, Height = 800 }; host.Show();
        try
        {
            var primary = Assert.Single(host.GetVisualDescendants().OfType<Button>(), button => button.Classes.Contains("primary"));
            Assert.Equal("Get started", AutomationProperties.GetName(primary));
            Assert.DoesNotContain(host.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Start with a first task");

            Click(host, "Get started"); Click(host, "Skip for now"); Click(host, "Skip for now"); Click(host, "Skip for now");
            AssertText(host, "Ready to ask T-Rex");
            var shortcut = AssertButton(host, "Start with a first task");
            Assert.False(shortcut.Classes.Contains("primary"));
            Assert.Single(host.GetVisualDescendants().OfType<Button>(), button => button.Classes.Contains("primary"));

            Click(host, "Start with a first task");
            Assert.Equal(OnboardingView.FirstTaskRequest, workspace.State.DraftRequest);
            Assert.DoesNotContain("explain its structure", workspace.State.DraftRequest);
            Assert.DoesNotContain("existing checks", workspace.State.DraftRequest);
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    private static (Workspace Workspace, MainWindow Main) Create()
    {
        var root = Path.Combine(Path.GetTempPath(), "tirex-onboarding-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.EnabledAgents = ["existing-agent"];
        core.Settings.ActiveJobTeam = "research-lab";
        core.Discovery.Save(new DiscoveryResult(DateTimeOffset.UtcNow,
            [new DiscoveredItem { Id = "codex", Name = "Codex", Kind = DiscoveredKind.Agent, HasAdapter = true, Status = AgentStatus.Supported }]));
        var workspace = new Workspace(core, project);
        return (workspace, new MainWindow(workspace));
    }

    private static Button AssertButton(Window host, string text) => Assert.Single(host.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == text);
    private static void Click(Window host, string text) { AssertButton(host, text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); host.UpdateLayout(); }
    private static void AssertText(Window host, string text) => Assert.Contains(host.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == text);
}
