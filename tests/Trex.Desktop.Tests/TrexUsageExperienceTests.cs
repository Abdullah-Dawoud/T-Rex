using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexUsageExperienceTests
{
    [AvaloniaFact]
    public void Usage_view_keeps_unknowns_distinct_from_measured_zero_and_discloses_model_provenance()
    {
        var session = new Session();
        session.Runs.Add(new() { Agent = "Native engineer", Provider = "Native CLI", Model = "Auto" });
        session.Runs.Add(new() { Agent = "Reporter", Provider = "Fixture provider", Model = "exact-model", ModelReported = true, Usage = new() { InputTokens = 0, OutputTokens = 0, CostUsd = 0 } });
        var view = UsageContributionView.Build(UsageLedger.Contributions(session));
        var host = new Window { Width = 480, Height = 800, Content = new ScrollViewer { Content = view } }; host.Show(); host.UpdateLayout();
        try
        {
            var text = string.Join('\n', view.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
            Assert.Contains("Model not reported (automatic selection)", text);
            Assert.Contains("Total reported tokens: 0", text); Assert.Contains("Total reported tokens: Not reported by provider", text);
            Assert.Contains("$0 reported", text); Assert.Contains("Cost unavailable", text);
            Assert.Contains("Model identity reported by provider", text);
            Assert.Equal(2, view.GetVisualDescendants().OfType<Expander>().Count());
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public void Usage_task_picker_isolates_selected_task_and_foreign_project_history_is_blocked()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-usage-ui-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home"))); core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        var session = new Session { Project = Path.Combine(root, "foreign"), Status = SessionStatus.Unverified };
        session.Tasks.Add(new() { Id = "one", Title = "First task" }); session.Tasks.Add(new() { Id = "two", Title = "Second task" });
        session.Runs.Add(new() { TaskId = "one", Agent = "First agent", Provider = "P", Model = "first-model" });
        session.Runs.Add(new() { TaskId = "two", Agent = "Second agent", Provider = "P", Model = "second-model" });
        workspace.ShowSession(session);
        var view = new RuntimeActivityView(main, initialTab: "Usage"); var host = new Window { Width = 600, Height = 800, Content = view }; host.Show(); host.UpdateLayout();
        try
        {
            var scope = view.GetVisualDescendants().OfType<ComboBox>().Single(item => Avalonia.Automation.AutomationProperties.GetName(item) == "Usage scope");
            scope.SelectedIndex = 1; host.UpdateLayout();
            var text = string.Join('\n', view.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
            Assert.Contains("first-model", text); Assert.DoesNotContain("second-model", text);
            Assert.Single(view.GetVisualDescendants().OfType<Expander>()).IsExpanded = true;
            RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, Title = "New progress" });
            view.Refresh(); host.UpdateLayout();
            Assert.True(Assert.Single(view.GetVisualDescendants().OfType<Expander>()).IsExpanded);
            scope = view.GetVisualDescendants().OfType<ComboBox>().Single(item => Avalonia.Automation.AutomationProperties.GetName(item) == "Usage scope");
            scope.SelectedIndex = 2; host.UpdateLayout();
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Select this session's project to inspect its retained project usage.");
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Agent_status_uses_observed_runs_not_configured_provider_and_exposes_action_and_history()
    {
        var session = new Session { Status = SessionStatus.Running };
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, RunId = "r", Agent = "Working agent", Provider = "P", Model = "M", Title = "Implementation", TaskId = "t" });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.CommandStarted, RunId = "r", Agent = "Working agent", Title = "Read repository" });
        session.Runs.Add(new() { RunId = "r", Agent = "Working agent", Model = "provider-exact-model", ModelReported = true });
        var view = AgentStatusView.Build(session, RuntimeEvents.Snapshot(session));
        var host = new Window { Width = 480, Height = 600, Content = view }; host.Show(); host.UpdateLayout();
        try
        {
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Working agent");
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Read repository");
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), block => block.Text?.Contains("provider-exact-model (provider reported)") == true);
            Assert.Single(view.GetVisualDescendants().OfType<Expander>());
        }
        finally { host.Close(); }
    }
}
