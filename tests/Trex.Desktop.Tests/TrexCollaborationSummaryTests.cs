using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexCollaborationSummaryTests
{
    [Theory]
    [InlineData("Cancelled", "Stopped by you")]
    [InlineData("Interrupted", "Incomplete")]
    public void Stopped_participant_keeps_explicit_outcome(string outcome, string word)
    {
        var session = new Session { Runs = [new() { Agent = "Maker", Outcome = outcome }] };
        Assert.Equal(word, Assert.Single(TaskContributionProjection.Build(session).Participants).State);
    }
    [AvaloniaTheory]
    [InlineData(720)]
    [InlineData(900)]
    public void Open_utility_does_not_cover_Team_Skills_or_answer(double width)
    {
        WithWindow((main, workspace) =>
        {
            main.Width = width; main.ShowSurface(WorkspaceSurface.Activity); main.UpdateLayout();
            var panelStart = main.WorkspacePanel.TranslatePoint(default, main)!.Value.X;
            foreach (var name in new[] { "Team", "Persistent skills for this project or chat" })
            {
                var button = main.GetVisualDescendants().OfType<Button>().Single(item => AutomationProperties.GetName(item) == name);
                var right = button.TranslatePoint(new Point(button.Bounds.Width, 0), main)!.Value.X;
                Assert.True(button.IsVisible && right <= panelStart, $"{name} right {right} covered by panel at {panelStart}");
            }
        });
    }
    [Fact]
    public void Missing_durations_are_partial_and_execution_order_survives_wall_clock_reversal()
    {
        var session = new Session();
        session.Runs.Add(new() { Agent = "Maker", At = DateTimeOffset.UtcNow.AddDays(1), Seconds = 10, Outcome = "Failed" });
        session.Runs.Add(new() { Agent = "Maker", At = DateTimeOffset.UtcNow, Seconds = 0, Outcome = "Ok" });
        var row = Assert.Single(TaskContributionProjection.Build(session).Participants);
        Assert.Equal(10, row.ActiveSeconds); Assert.True(row.DurationPartial); Assert.Equal("Completed", row.State);
    }
    [Fact]
    public void Monotonic_outcome_survives_clock_reversal_and_unknown_stays_unknown()
    {
        var session = new Session { CreatedAt = DateTimeOffset.UtcNow, CompletedAt = DateTimeOffset.UtcNow.AddDays(-1),
            Outcome = new() { Seconds = 117, ElapsedSource = "Monotonic request" } };
        var actual = TaskContributionProjection.Build(session);
        Assert.Equal(117, actual.ElapsedSeconds); Assert.False(actual.TimestampEstimate); Assert.Null(actual.Tokens);
        session.Outcome.ElapsedSource = "";
        Assert.Null(TaskContributionProjection.Build(session).ElapsedSeconds);
        Assert.Equal("duration unavailable", TaskContributionProjection.Duration(double.NaN));
    }

    [Fact]
    public void Parallel_runs_missing_fields_and_nested_envelopes_do_not_inflate_total()
    {
        var session = new Session { Outcome = new() { Seconds = 117, ElapsedSource = "Monotonic request" } };
        session.Agents.Add("Configured but idle");
        session.Runs.Add(new() { RunId = "a", Agent = "Maker", Model = "M", ModelReported = true, Seconds = 78,
            Usage = new() { InputTokens = 100, OutputTokens = 20 } });
        session.Runs.Add(new() { RunId = "b", Agent = "Reviewer", Seconds = 42, Outcome = "TimedOut",
            Usage = new() { InputTokens = 10 } });
        foreach (var parent in new[] { "a", "nested" }) RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.UsageUpdated,
            RunId = "a", ParentId = parent, Agent = "Maker", Usage = new() { InputTokens = 9999, OutputTokens = 9999 } });
        var result = TaskContributionProjection.Build(session);
        Assert.Equal(117, result.ElapsedSeconds); Assert.Equal(120, result.Participants.Sum(row => row.ActiveSeconds));
        Assert.Equal(130, result.Tokens); Assert.True(result.Partial); Assert.Equal(2, result.Participants.Length);
        Assert.Equal("Not finished · timed out", result.Participants.Single(row => row.Agent == "Reviewer").State);
    }

    [AvaloniaFact]
    public void Empty_Team_and_Skills_stay_visible_and_draft_survives_selection()
    {
        WithWindow((main, workspace) =>
        {
            var page = main.Page<HomePage>("home"); page.SetRequest("Keep this draft · مراجعة"); main.UpdateLayout();
            var team = main.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Team");
            var skills = main.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Persistent skills for this project or chat");
            Assert.True(team.IsVisible); Assert.True(skills.IsVisible);
            Assert.Contains(team.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Team · " + Trex.Core.Teams.AutoTeams.Name);
            Assert.Contains(skills.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Skills");
            Assert.Contains(main.GetVisualDescendants().OfType<TextBox>(), box => box.Text == "Keep this draft · مراجعة");
        });
    }

    [AvaloniaFact]
    public void Final_answer_precedes_expandable_execution_details_with_elapsed_and_reported_tokens()
    {
        WithWindow((main, workspace) =>
        {
            var start = DateTimeOffset.UtcNow.AddMinutes(-3);
            var session = new Session { Mode = "ask", CreatedAt = start, Status = SessionStatus.CompleteWithFallback,
                Request = "Synthetic collaboration fixture", Outcome = new() { Reason = "Canonical fixture answer", Seconds = 117 } };
            session.Runs.Add(new() { RunId = "maker", Agent = "Local maker", Model = "reported-maker", ModelReported = true, At = start,
                Seconds = 78, Purpose = "Inspect project", Outcome = "Ok", Usage = new() { InputTokens = 100, OutputTokens = 20 } });
            session.Runs.Add(new() { RunId = "reviewer", Agent = "Local reviewer", Model = "Auto", At = start.AddSeconds(30),
                Seconds = 42, Purpose = "Review implementation", Outcome = "Unavailable" });
            RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Source = RuntimeEventSource.Synthetic, RunId = "maker", Agent = "Local maker", At = start });
            RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.TaskCompleted, Source = RuntimeEventSource.Synthetic, State = "CompleteWithFallback", At = start.AddSeconds(117) });
            workspace.ShowSession(session); main.UpdateLayout();
            main.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Details of this answer, hidden")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
            var labels = main.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(labels, text => text.Contains("Local maker")); Assert.Contains(labels, text => text.Contains("Local reviewer"));
            Assert.Contains(labels, text => text == "1m 57s");
            Assert.Contains(labels, text => text == "120");
            Assert.Contains(labels, text => text == "not reported");
            var summary = main.GetVisualDescendants().OfType<Control>().Single(control => AutomationProperties.GetName(control) == "Execution summary");
            var answer = main.GetVisualDescendants().OfType<SelectableTextBlock>().First(block =>
                string.Concat(block.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text)) == "Canonical fixture answer");
            Assert.True(answer.TranslatePoint(default, main)!.Value.Y < summary.TranslatePoint(default, main)!.Value.Y);
        });
    }

    [AvaloniaFact]
    public void Each_turns_execution_summary_names_the_request_it_belongs_to()
    {
        WithWindow((main, workspace) =>
        {
            var start = DateTimeOffset.UtcNow.AddMinutes(-3);
            var session = new Session { Mode = "ask", CreatedAt = start, Status = SessionStatus.Complete,
                Request = RevisionRequest.Prefix + "create a file named r30.txt with one line: hello r30", Outcome = new() { Reason = "Done", Seconds = 43 } };
            session.Runs.Add(new() { RunId = "maker", Agent = "Local maker", Model = "m", At = start, Seconds = 10, Outcome = "Ok", Usage = new() { InputTokens = 100, OutputTokens = 20 } });
            workspace.ShowSession(session); main.UpdateLayout();
            main.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Details of this answer, hidden")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            main.UpdateLayout();
            var summary = main.GetVisualDescendants().OfType<Control>().Single(control => AutomationProperties.GetName(control) == "Execution summary");
            var labels = summary.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(labels, text => text.Contains("create a file named r30.txt"));
            Assert.DoesNotContain(labels, text => text.Contains("Revise the existing"));
        });
    }

    private static void WithWindow(Action<MainWindow, Workspace> action)
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-contribution-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace) { Width = 1100, Height = 850 };
        try { main.Show(); main.Navigate("home"); main.UpdateLayout(); action(main, workspace); }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
