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
            // What a person reads, not how many folds the layout happens to have: the reported total, the fact that not
            // everything was reported, a real zero where the provider said zero, and an unknown where it said nothing.
            Assert.Contains("Model not reported (automatic selection)", text);
            Assert.Contains("model not confirmed", text);
            Assert.Contains("Total reported tokens: 0", text);
            Assert.Contains("did not report", text);
            Assert.Contains("Tokens not reported by provider", text);
            Assert.Contains("$0 reported", text);
            Assert.Contains("Cost unavailable", text);
            // A measured zero is printed as a zero; an unknown never is.
            Assert.DoesNotContain("0 tokens · Cost unavailable", text);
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
            RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, Title = "New progress" });
            view.Refresh(); host.UpdateLayout();
            var after = string.Join('\n', view.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
            Assert.Contains("first-model", after); Assert.DoesNotContain("second-model", after);
            scope = view.GetVisualDescendants().OfType<ComboBox>().Single(item => Avalonia.Automation.AutomationProperties.GetName(item) == "Usage scope");
            scope.SelectedIndex = 2; host.UpdateLayout();
            // baf332117 (wording lane, "Usage and activity say what they mean") reworded this hint; the assertion named the old sentence.
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Choose this chat's project to see what it has used.");
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void An_agent_row_states_the_call_outcome_in_words_not_the_engines_code()
    {
        // The completion event carries the engine's code for how the call ended. Printed raw it reads like the run's own
        // outcome spelled the same, so the row states it in the words the rest of the app uses for one.
        var session = new Session { Status = SessionStatus.Complete };
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, RunId = "c", Agent = "Working agent", Provider = "P", Model = "M", Title = "Implementation", TaskId = "t" });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentCompleted, RunId = "c", ParentId = "c", Agent = "Working agent", Title = "Implementation: Ok", State = "Ok", Seconds = 12.4 });
        var view = AgentStatusView.Build(session, RuntimeEvents.Snapshot(session));
        var host = new Window { Width = 480, Height = 600, Content = view }; host.Show(); host.UpdateLayout();
        try
        {
            var text = string.Join('\n', view.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
            // c7c60eccd (wording lane, "One table says how a run ended") made RunOutcomeWords the one table, with a closed set
            // of Completed / Failed / Stopped by you / Incomplete; an "Ok" run is "Completed" now, not "Finished".
            Assert.Contains("Completed", text);
            Assert.DoesNotContain("Ok ·", text);
        }
        finally { host.Close(); }

        var slow = new Session { Status = SessionStatus.Complete };
        RuntimeEvents.Append(slow, new() { Kind = RuntimeEventKind.AgentStarted, RunId = "d", Agent = "Working agent", Provider = "P", Model = "M", Title = "Implementation", TaskId = "t" });
        RuntimeEvents.Append(slow, new() { Kind = RuntimeEventKind.Error, RunId = "d", ParentId = "d", Agent = "Working agent", Title = "Implementation: TimedOut", State = "TimedOut", Seconds = 90 });
        var slowView = AgentStatusView.Build(slow, RuntimeEvents.Snapshot(slow));
        var slowHost = new Window { Width = 480, Height = 600, Content = slowView }; slowHost.Show(); slowHost.UpdateLayout();
        try
        {
            var text = string.Join('\n', slowView.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
            // Same table: a timed-out call is "Failed · timed out" now, not the standalone "Timed out" the row used before c7c60eccd.
            Assert.Contains("timed out", text);
            Assert.DoesNotContain("TimedOut", text);
        }
        finally { slowHost.Close(); }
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
            var agentText = string.Join('\n', view.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
            Assert.Contains("provider-exact-model", agentText);
            // A model the provider did not confirm says so; a confirmed one needs no caveat, so silence is the default.
            var unconfirmed = new Session { Status = SessionStatus.Running };
            RuntimeEvents.Append(unconfirmed, new() { Kind = RuntimeEventKind.AgentStarted, RunId = "u", Agent = "Working agent", Provider = "P", Model = "Auto", Title = "Implementation", TaskId = "t" });
            var unconfirmedView = AgentStatusView.Build(unconfirmed, RuntimeEvents.Snapshot(unconfirmed));
            var unconfirmedHost = new Window { Width = 480, Height = 600, Content = unconfirmedView };
            unconfirmedHost.Show(); unconfirmedHost.UpdateLayout();
            var unconfirmedText = string.Join('\n', unconfirmedView.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
            unconfirmedHost.Close();
            // An unknown model is named as unknown; that is the whole fact, so nothing is added on top of it.
            Assert.Contains("Model not reported (automatic selection)", unconfirmedText);
        }
        finally { host.Close(); }
    }
}
