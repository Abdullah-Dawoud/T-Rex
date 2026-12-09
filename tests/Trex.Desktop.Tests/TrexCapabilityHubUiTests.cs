using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>The Tools hub: one list over every capability type, with tabs, search, filters and per-type management.</summary>
public sealed class TrexCapabilityHubUiTests
{
    private static Button Named(Control root, string name) => root.GetLogicalDescendants().OfType<Button>()
        .First(item => AutomationProperties.GetName(item) == name);

    private static string[] Texts(Control root) => root.GetLogicalDescendants().OfType<TextBlock>().Select(item => item.Text ?? "").ToArray();

    private static void Click(Control root, string name)
    {
        Named(root, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static (TrexCore Core, Workspace Workspace, MainWindow Main, string Root) Start(string label)
    {
        var root = Path.Combine(Path.GetTempPath(), label + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        return (core, workspace, new MainWindow(workspace), root);
    }

    [AvaloniaFact]
    public void Production_management_opens_the_scoped_grant_from_outside_tools()
    {
        var root = Path.Combine(Path.GetTempPath(), "production-grant-ui-" + Guid.NewGuid().ToString("N"));
        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        if (core.Platform.Os != OsKind.Windows) return;
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var tool = Trex.Core.Connections.ProductionTools.FindDefinition("blender")!;
        var executable = Path.Combine(core.Platform.Paths.DataRoot, "runtimes", "production", tool.Id, tool.Portable!.Executable);
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllBytes(executable, []);
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        try
        {
            var page = main.Page<ConnectionsPage>("connections");
            page.ShowProductionTool(tool.Id);
            var grant = Assert.Single(page.View.GetLogicalDescendants().OfType<CheckBox>(),
                item => AutomationProperties.GetName(item) == "Allow Blender in this workspace");
            Assert.False(core.SettingsStore.LoadProject(project).ProductionToolGrants.Contains(tool.Id));
            grant.IsChecked = true;
            Assert.Contains(tool.Id, core.SettingsStore.LoadProject(project).ProductionToolGrants);
            Assert.DoesNotContain(tool.Id, core.SettingsStore.LoadProject(root).ProductionToolGrants);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Tools_opens_on_what_is_installed_and_every_tab_answers_its_question()
    {
        var (core, workspace, main, _) = Start("tools-tabs-");
        try
        {
            core.Skills.AddMcpServer("Journey server", FakeAgentLocator.Find(), ["mcp-server"], new Dictionary<string, string>());
            var page = main.Page<ConnectionsPage>("connections"); _ = page.View;
            page.OnShown();
            Dispatcher.UIThread.RunJobs();
            var view = page.View;
            foreach (var tab in new[] { "Installed", "Discover", "Connected tools", "Needs attention", "Add" })
                Assert.Contains(view.GetLogicalDescendants().OfType<Button>(), item => AutomationProperties.GetName(item) == "Tools: " + tab);
            // Skills have their own page and their own count, so Tools points at them rather than counting them again.
            Assert.DoesNotContain(view.GetLogicalDescendants().OfType<Button>(), item => AutomationProperties.GetName(item) == "Tools: Skills");
            Assert.Contains(view.GetLogicalDescendants().OfType<Button>(), item => AutomationProperties.GetName(item) == "Open Skills");
            Assert.Contains(Texts(view), text => text.Contains("What you already have"));
            // The server added above is installed, so it is listed first, with its type and where it came from.
            Assert.Contains(Texts(view), text => text == "Journey server");
            Assert.Contains(Texts(view), text => text == "Connected tool");
            Assert.Contains(Texts(view), text => text.Contains("installed"));

            Click(view, "Tools: Discover");
            Assert.Contains(Texts(view), text => text.Contains("What you can add"));
            Assert.DoesNotContain(Texts(view), text => text == "Journey server");
            // The GitHub library is listed here, with its source, not hidden in a separate section.
            Assert.Contains(Texts(view), text => text == "GitHub project");
            Assert.Contains(Texts(view), text => text == "GitHub library");

            Click(view, "Tools: Add");
            Assert.Contains(Texts(view), text => text == "From a GitHub folder");
            Assert.Contains(Texts(view), text => text == "Add a connected tool");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Search_and_type_filter_narrow_the_list()
    {
        var (core, workspace, main, _) = Start("tools-search-");
        try
        {
            var page = main.Page<ConnectionsPage>("connections"); _ = page.View;
            var view = page.View;
            Click(view, "Tools: Discover");
            var search = view.GetLogicalDescendants().OfType<TextBox>().Single();
            var before = view.GetLogicalDescendants().OfType<Button>().Count(item => AutomationProperties.GetName(item).StartsWith("Details: "));
            Assert.True(before > 3);
            search.Text = "zzz-no-such-capability";
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(Texts(view), text => text == "Nothing matches.");
            search.Text = "";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(before, view.GetLogicalDescendants().OfType<Button>().Count(item => AutomationProperties.GetName(item).StartsWith("Details: ")));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void A_skill_copied_into_the_skills_folder_appears_by_itself_and_can_be_registered()
    {
        var (core, workspace, main, _) = Start("tools-custom-skill-");
        try
        {
            var folder = Path.Combine(core.Platform.Paths.Skills, "my-hand-made-skill");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "SKILL.md"), "---\nname: My hand made skill\ndescription: Checks release notes before publishing.\n---\nCheck the notes.\n");
            var page = main.Page<ConnectionsPage>("connections"); _ = page.View;
            page.OnShown();
            Dispatcher.UIThread.RunJobs();
            var view = page.View;
            Assert.Contains(Texts(view), text => text == "My hand made skill");
            Assert.Contains(Texts(view), text => text.Contains("Found, not registered yet"));
            Assert.Contains(Texts(view), text => text == "Custom · found in skills folder");
            Assert.Contains(view.GetLogicalDescendants().OfType<Button>(), item => AutomationProperties.GetName(item) == "Register: My hand made skill");
            // It is only reported. Nothing loaded it, so no agent can use it.
            Assert.DoesNotContain(core.Skills.Installed(), skill => skill.Manifest.Name == "My hand made skill");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
