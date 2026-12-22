using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexDailyWorkspaceTests
{
    [AvaloniaFact]
    public void Dialog_contains_tab_navigation_and_blocks_background_shortcuts()
    {
        var (workspace, main) = Setup(); main.Show(); main.UpdateLayout();
        try
        {
            var theme = workspace.Settings.Theme;
            _ = main.Dialogs.ShowAsync("Read output", new TextBox { Text = "local output", IsReadOnly = true }, ["Close"]);
            Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(main.Dialogs));
            var toggle = Assert.Single(main.KeyBindings, binding => binding.Gesture?.Key == Key.L);
            toggle.Command!.Execute(null);
            Assert.Equal(theme, workspace.Settings.Theme);
            Assert.True(main.Dialogs.IsOpen);
            main.Dialogs.Close(0);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Home_defaults_to_simple_progress_without_search_or_diagnostic_spam()
    {
        var (workspace, main) = Setup();
        workspace.ShowSession(Fixture());
        var view = new RuntimeActivityView(main, compact: true);
        var host = new Window { Width = 720, Height = 900, Content = view }; host.Show(); host.UpdateLayout();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        try
        {
            var disclosure = Assert.Single(view.GetVisualDescendants().OfType<ComboBox>(), item => AutomationProperties.GetName(item) == "Activity detail level");
            Assert.Equal(0, disclosure.SelectedIndex);
            Assert.Equal(new[] { "Simple", "Detailed", "Diagnostic" }, disclosure.ItemsSource!.Cast<string>());
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBox>(), Visible);
            var rows = Assert.Single(view.GetVisualDescendants().OfType<ListBox>(), item => item.ItemsSource is IEnumerable<ActivityGroup>);
            var groups = rows.ItemsSource!.Cast<ActivityGroup>().ToArray();
            Assert.InRange(groups.Length, 1, 6);
            Assert.Contains(groups, group => group.Events.Any(item => item.Id == "current-command"));
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Current action");
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), item => Visible(item) && (item.Text ?? "").Contains("Observed by Trex"));
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Detailed_groups_evidence_and_diagnostic_exposes_every_retained_event()
    {
        var (workspace, main) = Setup(); var session = Fixture(); workspace.ShowSession(session);
        var view = new RuntimeActivityView(main, compact: true);
        var host = new Window { Width = 720, Height = 900, Content = view }; host.Show(); host.UpdateLayout();
        try
        {
            var disclosure = Assert.Single(view.GetVisualDescendants().OfType<ComboBox>(), item => AutomationProperties.GetName(item) == "Activity detail level");
            disclosure.SelectedIndex = 1; host.UpdateLayout();
            Assert.Contains(view.GetVisualDescendants().OfType<TextBox>(), Visible);
            var groups = Assert.Single(view.GetVisualDescendants().OfType<ListBox>(), item => item.ItemsSource is IEnumerable<ActivityGroup>).ItemsSource!.Cast<ActivityGroup>().ToArray();
            Assert.Contains(groups, group => group.Events.Count > 1);
            disclosure.SelectedIndex = 2; host.UpdateLayout();
            var diagnostic = Assert.Single(view.GetVisualDescendants().OfType<ListBox>(), item => item.ItemsSource is IEnumerable<ActivityGroup>).ItemsSource!.Cast<ActivityGroup>().ToArray();
            Assert.Equal(session.Events.Count, diagnostic.Length);
            Assert.All(diagnostic, group => Assert.Single(group.Events));
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), text => (text.Text ?? "").Contains("Synthetic / demo"));
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Everyday_utilities_are_one_click_and_selection_survives_panel_recreation()
    {
        var (workspace, main) = Setup(); var panel = main.WorkspacePanel;
        if (panel.Parent is Border owner) owner.Child = null;
        var host = new Window { Width = 340, Height = 850, Content = panel }; host.Show(); host.UpdateLayout();
        try
        {
            foreach (var surface in new[] { WorkspaceSurface.Terminal, WorkspaceSurface.Changes, WorkspaceSurface.Files, WorkspaceSurface.Activity })
            {
                var picker = panel.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "More workspace utilities");
                picker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); host.UpdateLayout();
                var entry = picker.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Header?.ToString()?.Split("  ·")[0] == surface.ToString());
                entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); picker.ContextMenu.Close(); host.UpdateLayout();
                Assert.Equal(surface, panel.SelectedSurface);
                // Each of them is also one click away in the row of tabs, and the open one shows its name.
                var tab = Assert.Single(panel.GetVisualDescendants().OfType<Button>(), button => button.Classes.Contains("paneltab") && button.Classes.Contains("active"));
                Assert.Contains(tab.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == surface.ToString());
            }
            panel.Select(WorkspaceSurface.Files);
            var restored = new WorkspacePanel(main);
            host.Content = restored; host.UpdateLayout();
            Assert.Contains(restored.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Files");
            Assert.Contains(restored.KeyBindings, binding => binding.Gesture?.Key == Key.D1 && binding.Gesture.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift));
            var more = Assert.Single(restored.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "More workspace utilities");
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var names = more.ContextMenu!.Items.OfType<MenuItem>().Select(item => item.Header?.ToString() ?? "").ToArray();
            foreach (var name in new[] { "Agents", "Memory", "Usage", "Graph", "Problems", "Tools", "Browser", "Preview", "Connections" })
                Assert.Contains(names, value => value.StartsWith(name, StringComparison.Ordinal));
            more.ContextMenu.Close();
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void New_agent_command_does_not_replace_the_user_terminal_tab()
    {
        var (workspace, main) = Setup(); var panel = main.WorkspacePanel;
        if (panel.Parent is Border owner) owner.Child = null;
        var host = new Window { Width = 500, Height = 850, Content = panel }; host.Show();
        try
        {
            panel.OpenTerminal(); host.UpdateLayout();
            var tabs = Assert.Single(panel.GetVisualDescendants().OfType<TabControl>(), control => control.SelectedItem is TabItem { Content: TerminalTab });
            var userTab = tabs.SelectedItem;
            var observe = typeof(WorkspacePanel).GetMethod("ObserveAgentActivity", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            observe.Invoke(panel, new object[] { "Fixture agent", new Trex.Core.Agents.AgentActivity(Trex.Core.Agents.ActivityKind.ToolStarted, "dotnet test")
                { Id = "agent-command", Surface = Trex.Core.Agents.AgentSurface.Terminal } });
            host.UpdateLayout();
            Assert.Same(userTab, tabs.SelectedItem);
            // Production monitor + the user's shell + the observed agent command.
            Assert.Equal(3, tabs.ItemsSource!.Cast<TabItem>().Count());
            Assert.Single(tabs.ItemsSource!.Cast<TabItem>(), item => item.Content is TerminalTab);
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }
    [AvaloniaFact]
    public void Multiple_user_tabs_can_be_added_and_closed_without_losing_other_sessions()
    {
        var (workspace, main) = Setup(); var panel = main.WorkspacePanel;
        if (panel.Parent is Border owner) owner.Child = null;
        var host = new Window { Width = 500, Height = 850, Content = panel }; host.Show();
        try
        {
            panel.OpenTerminal(); host.UpdateLayout(); panel.OpenTerminal(); host.UpdateLayout();
            var tabs = Assert.Single(panel.GetVisualDescendants().OfType<TabControl>(), control => control.SelectedItem is TabItem { Content: TerminalTab });
            var selected = tabs.SelectedItem;
            var close = Assert.Single(panel.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Close Terminal 1");
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); host.UpdateLayout();
            // The Production monitor stays; only the closed shell goes and the other shell survives.
            Assert.Equal(2, tabs.ItemsSource!.Cast<TabItem>().Count());
            Assert.Same(selected, Assert.Single(tabs.ItemsSource!.Cast<TabItem>(), item => item.Content is TerminalTab));
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Observed_command_tabs_leave_room_for_a_user_shell()
    {
        var (workspace, main) = Setup(); var panel = main.WorkspacePanel;
        if (panel.Parent is Border owner) owner.Child = null;
        var host = new Window { Width = 500, Height = 850, Content = panel }; host.Show();
        try
        {
            var observe = typeof(WorkspacePanel).GetMethod("ObserveAgentActivity", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            for (var index = 0; index < 8; index++) observe.Invoke(panel, new object[] { "Fixture agent", new Trex.Core.Agents.AgentActivity(Trex.Core.Agents.ActivityKind.ToolStarted, "echo fixture")
                { Id = "observed-" + index, Surface = Trex.Core.Agents.AgentSurface.Terminal } });
            panel.Select(WorkspaceSurface.Terminal); host.UpdateLayout();
            var tabs = Assert.Single(panel.GetVisualDescendants().OfType<TabControl>());
            // Production monitor + 6 observed commands fill 7 of 8 slots; the last slot stays free for a shell.
            Assert.Equal(7, tabs.ItemsSource!.Cast<TabItem>().Count());
            Assert.DoesNotContain(tabs.ItemsSource!.Cast<TabItem>(), item => item.Content is TerminalTab);
            panel.OpenTerminal(); host.UpdateLayout();
            Assert.Equal(8, tabs.ItemsSource!.Cast<TabItem>().Count());
            Assert.Same(tabs.SelectedItem, Assert.Single(tabs.ItemsSource!.Cast<TabItem>(), item => item.Content is TerminalTab));
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }
    private static bool Visible(Control control) => control.IsVisible && control.GetVisualAncestors().OfType<Control>().All(parent => parent.IsVisible);
    private static (Workspace, MainWindow) Setup()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-daily-workspace-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); return (workspace, new MainWindow(workspace));
    }
    private static Session Fixture()
    {
        var session = new Session { Title = "Synthetic daily workflow", Status = SessionStatus.Running };
        for (var index = 0; index < 20; index++)
        {
            RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.FileRead, RunId = "run", Agent = "Engineer", Source = RuntimeEventSource.Synthetic, Title = "Read source " + index, Path = "src/مشروع/" + index + ".cs" });
            if (index % 4 == 0) RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.SkillUsed, RunId = "run", Agent = "Engineer", Source = RuntimeEventSource.Synthetic, Title = "Skill supplied" });
        }
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.TestCompleted, Source = RuntimeEventSource.Synthetic, Title = "Unit checks completed", ExitCode = 0 });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, Source = RuntimeEventSource.Synthetic, Title = "Internal progress marker" });
        RuntimeEvents.Append(session, new() { Id = "current-command", Kind = RuntimeEventKind.CommandStarted, Source = RuntimeEventSource.Synthetic, NativeId = "command", Title = "dotnet test --no-restore" });
        return session;
    }
}




