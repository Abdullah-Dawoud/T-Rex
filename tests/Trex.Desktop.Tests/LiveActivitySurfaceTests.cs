using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Avalonia.VisualTree;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Live activity spec items 1 to 6: the indicator keeps moving between events, the detail says what was not reported,
/// the timeline stays bounded, and the panels an event does not touch are skipped.
/// </summary>
public sealed class LiveActivitySurfaceTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Elapsed_time_advances_across_ticks_with_no_events()
    {
        var clock = new LiveActivityClock();
        clock.Work(true, Start);
        Assert.Equal("00:00", HomeLiveView.ClockText(clock.Elapsed));
        Assert.False(clock.Stalled);

        // A minute of a provider that says nothing: 240 ticks of the view's own 250 ms timer.
        for (var tick = 1; tick <= 240; tick++)
        {
            clock.Work(true, Start.AddMilliseconds(250 * tick));
            if (tick == 12) Assert.Equal("00:03", HomeLiveView.ClockText(clock.Elapsed));
        }
        Assert.Equal("01:00", HomeLiveView.ClockText(clock.Elapsed));
        // A minute of silence is normal for a thinking model; the engine's own silence limit decides when it is a stall.
        Assert.False(clock.Stalled);
        for (var tick = 241; tick <= 2640; tick++) clock.Work(true, Start.AddMilliseconds(250 * tick));
        Assert.True(clock.Stalled);
    }

    [Fact]
    public void An_event_clears_the_stall_reading_without_restarting_the_clock()
    {
        var clock = new LiveActivityClock { QuietAfter = TimeSpan.FromSeconds(20) };
        clock.Work(true, Start);
        clock.Work(true, Start.AddSeconds(25));
        Assert.True(clock.Stalled);

        clock.Event(Start.AddSeconds(25));
        Assert.False(clock.Stalled);
        Assert.Equal(TimeSpan.FromSeconds(25), clock.Elapsed);

        clock.Work(true, Start.AddSeconds(26));
        Assert.Equal(TimeSpan.FromSeconds(26), clock.Elapsed);
        Assert.False(clock.Stalled);
    }

    [Fact]
    public void The_clock_stops_and_clears_when_the_work_ends()
    {
        var clock = new LiveActivityClock();
        clock.Work(true, Start);
        clock.Work(true, Start.AddSeconds(10));
        clock.Work(false, Start.AddSeconds(11));
        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
        Assert.False(clock.Stalled);
    }

    [Theory]
    [InlineData(0, "00:00")]
    [InlineData(3, "00:03")]
    [InlineData(63, "01:03")]
    [InlineData(3600, "1:00:00")]
    [InlineData(3661, "1:01:01")]
    public void The_status_clock_reads_minutes_seconds_and_hours(int seconds, string expected) =>
        Assert.Equal(expected, HomeLiveView.ClockText(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void A_provider_that_reports_no_model_is_shown_as_not_reported()
    {
        var session = new Session { Status = SessionStatus.Running, Request = "Run detail" };
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Agent = "Builder", RunId = "run-1", Source = RuntimeEventSource.Trex });
        session.Runs.Add(new()
        {
            RunId = "run-1", Agent = "Builder", Provider = "codex-cli", Model = "configured-selection", ModelReported = false, Seconds = 42,
            Usage = new() { InputTokens = 1200, OutputTokens = 300, CostUsd = 0.12m },
        });

        var detail = Assert.Single(HomeLiveProjection.Build(session, true).Runs);
        Assert.Equal("Builder", detail.Agent);
        Assert.Equal("codex-cli", detail.Provider);
        Assert.Equal(HomeRunDetail.NotReported, detail.Model);
        Assert.False(detail.ModelReported);
        Assert.Contains("1,200 in", detail.Usage);
        Assert.Contains("300 out", detail.Usage);
        Assert.Contains("$0.12", detail.Usage);
        Assert.NotEmpty(detail.Elapsed);
    }

    [Fact]
    public void A_run_that_reports_nothing_says_not_reported_instead_of_blank()
    {
        var session = new Session { Status = SessionStatus.Running, Request = "Silent provider" };
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Agent = "Builder", RunId = "run-1", Source = RuntimeEventSource.Trex });
        session.Runs.Add(new() { RunId = "run-1", Agent = "Builder" });

        var detail = Assert.Single(HomeLiveProjection.Build(session, true).Runs);
        Assert.Equal(HomeRunDetail.NotReported, detail.Model);
        Assert.Equal(HomeRunDetail.NotReported, detail.Provider);
        Assert.Equal(HomeRunDetail.NotReported, detail.Usage);
        Assert.Empty(detail.Elapsed);
    }

    [Fact]
    public void A_two_thousand_event_refresh_stays_inside_its_measured_budget()
    {
        var session = new Session { Status = SessionStatus.Running, Request = "Long run" };
        for (var index = 0; index < 2000; index++)
            RuntimeEvents.Append(session, index % 7 == 0
                ? new() { Kind = RuntimeEventKind.Error, NativeType = "provider_failure", NativeId = "failure-" + (index % 5), Title = "Provider failed", Detail = "detail " + index, Agent = "Builder", RunId = "run-" + (index % 3), Source = RuntimeEventSource.Provider }
                : new() { Kind = RuntimeEventKind.ToolStarted, NativeType = "tool", NativeId = "tool-" + index, Title = "Tool " + index, Agent = "Builder", RunId = "run-" + (index % 3), Source = RuntimeEventSource.Provider });

        for (var warm = 0; warm < 3; warm++) HomeLiveProjection.Build(session, true);
        var started = Stopwatch.GetTimestamp();
        var snapshot = HomeLiveProjection.Build(session, true);
        var milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        // Measured budget for one full refresh of a 2000-event session, on CI hardware.
        const double budget = 1500;
        Assert.NotEmpty(snapshot.Steps);
        Assert.True(milliseconds < budget, $"A 2000-event refresh took {milliseconds:0.0} ms, over the {budget:0} ms budget.");
    }

    [Fact]
    public void The_roster_and_plan_keys_ignore_the_event_stream_and_follow_their_own_inputs()
    {
        var session = new Session { Id = "session-1", Status = SessionStatus.Running, Request = "Keys" };
        session.Tasks.Add(new TaskItem { Id = "t1", Title = "One", State = TaskState.Running });
        var roster = HomePage.RosterKey(session, chatAgents: 2, configuredAgents: 3);
        var plan = HomePage.PlanKey(session);

        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.ToolStarted, NativeType = "tool", NativeId = "tool-1", Title = "Tool", Agent = "Builder", RunId = "run-1", Source = RuntimeEventSource.Provider });
        Assert.Equal(roster, HomePage.RosterKey(session, chatAgents: 2, configuredAgents: 3));
        Assert.Equal(plan, HomePage.PlanKey(session));

        session.Tasks[0].State = TaskState.Done;
        Assert.NotEqual(plan, HomePage.PlanKey(session));
        Assert.NotEqual(roster, HomePage.RosterKey(session, chatAgents: 3, configuredAgents: 3));
    }

    [Fact]
    public void Long_command_output_folds_and_says_how_many_lines_it_holds_back()
    {
        var output = string.Join('\n', Enumerable.Range(1, 30).Select(line => "line " + line));
        var (shown, hidden) = RuntimeDetailsView.Fold(output, expanded: false);
        Assert.Equal(20, shown.Split('\n').Length);
        Assert.Equal(10, hidden);

        var (all, none) = RuntimeDetailsView.Fold(output, expanded: true);
        Assert.Equal(output, all);
        Assert.Equal(0, none);

        Assert.Equal(("two lines", 0), RuntimeDetailsView.Fold("two lines", expanded: false));
        Assert.Equal(("", 0), RuntimeDetailsView.Fold("", expanded: false));
    }

    private static ActivityGroup Group(params RuntimeEvent[] events) => new("Tools", "Step", events);

    private static RuntimeEvent Event(RuntimeEventKind kind, string title, string native = "", string path = "", string detail = "") =>
        new() { Kind = kind, Title = title, NativeId = native, NativeType = native.Length > 0 ? "tool" : "", Path = path, Detail = detail, Agent = "Builder", RunId = "run-1" };

    [Fact]
    public void A_failed_group_carries_failed_and_warning_badges_and_a_finished_one_says_done()
    {
        var failed = Group(Event(RuntimeEventKind.Error, "Provider failed"), Event(RuntimeEventKind.Error, "Retry failed"),
            Event(RuntimeEventKind.Retry, "Retrying"), Event(RuntimeEventKind.ToolCompleted, "Read"));
        var badges = RuntimeDetailsView.Badges(failed);
        Assert.Contains(("Failed", Tone.Danger, 2), badges);
        Assert.Contains(("Warning", Tone.Warning, 1), badges);
        Assert.DoesNotContain(badges, badge => badge.Text == "Completed");

        var finished = Group(new RuntimeEvent { Kind = RuntimeEventKind.CommandCompleted, Title = "npm test", ExitCode = 0 });
        var done = Assert.Single(RuntimeDetailsView.Badges(finished));
        Assert.Equal(("Completed", Tone.Success, 0), done);
    }

    [Fact]
    public void A_fallback_step_is_labelled_and_a_failed_one_is_not_called_done()
    {
        var fallback = Group(new RuntimeEvent { Kind = RuntimeEventKind.SubAgentStarted, Title = "Local fallback fixture" },
            new RuntimeEvent { Kind = RuntimeEventKind.Error, Title = "Provider failed" });
        var badges = RuntimeDetailsView.Badges(fallback);
        Assert.Contains(("After a retry", Tone.Warning, 1), badges);
        Assert.Contains(("Failed", Tone.Danger, 1), badges);
        Assert.DoesNotContain(badges, badge => badge.Text == "Completed");
    }

    [Fact]
    public void A_started_call_and_its_completion_are_one_tool_call()
    {
        var group = Group(Event(RuntimeEventKind.ToolStarted, "read_file", "call-1", "src/Live.cs"),
            Event(RuntimeEventKind.ToolCompleted, "read_file", "call-1", "src/Live.cs"),
            Event(RuntimeEventKind.ToolStarted, "grep", "call-2", "", "\"TimelineGroups\" · 2 matches"),
            Event(RuntimeEventKind.ToolStarted, "apply_patch", "call-3", "", "+38 −6 lines"));
        var calls = RuntimeDetailsView.ToolCalls(group);
        Assert.Equal(3, calls.Length);
        Assert.Equal(("read_file", "src/Live.cs"), calls[0]);
        Assert.Equal("grep", calls[1].Name);
        Assert.Contains("2 matches", calls[1].Detail);
        Assert.Equal("read_file · grep · apply_patch", RuntimeDetailsView.ToolSummary(group));
    }

    [Fact]
    public void A_long_tool_block_says_how_many_calls_it_does_not_show()
    {
        var group = Group(Enumerable.Range(1, 5).Select(index => Event(RuntimeEventKind.ToolStarted, "tool-" + index, "call-" + index)).ToArray());
        Assert.Equal("tool-1 · tool-2 · tool-3 · +2 more", RuntimeDetailsView.ToolSummary(group));
    }

    [Fact]
    public void Changed_files_carry_the_counts_the_session_recorded_and_never_a_guess()
    {
        var group = Group(Event(RuntimeEventKind.FileChanged, "Changed HomeLiveView.cs", path: "src/Trex.Desktop/Pages/HomeLiveView.cs"),
            Event(RuntimeEventKind.FileChanged, "Changed untracked.cs", path: "src/untracked.cs"));
        var changes = new List<FileChange>
        {
            new() { Path = "src/Trex.Desktop/Pages/HomeLiveView.cs", Kind = "modified", Added = 38, Removed = 6 },
            new() { Path = "src/Other.cs", Kind = "modified", Added = 2, Removed = 1 },
        };
        var file = Assert.Single(RuntimeDetailsView.ChangedFiles(changes, group));
        Assert.Equal(38, file.Added);
        Assert.Equal(6, file.Removed);
    }

    [Fact]
    public void The_live_header_reads_working_stalled_done_and_nothing_else()
    {
        var working = LiveHeaderState.From(Trex.Core.Sessions.SessionStatus.Running, stalled: false, "");
        Assert.Equal(("Working", "AccentBrush", true), (working.Label, working.DotBrush, working.Animating));

        var stalled = LiveHeaderState.From(Trex.Core.Sessions.SessionStatus.Running, stalled: true, "");
        Assert.Equal("Stalled", stalled.Label);
        Assert.Equal("DangerBrush", stalled.DotBrush);
        Assert.False(stalled.Animating);

        var done = LiveHeaderState.From(Trex.Core.Sessions.SessionStatus.Complete, false, "2m 14s", reviewClean: true);
        Assert.Equal("Completed in 2m 14s", done.Label);
        Assert.Equal("SuccessBrush", done.DotBrush);
        // The colour reads the review, not the phase word: a finished run whose review was skipped or failed keeps the label and warns.
        var unreviewed = LiveHeaderState.From(Trex.Core.Sessions.SessionStatus.Complete, false, "2m 14s");
        Assert.Equal("Completed in 2m 14s", unreviewed.Label);
        Assert.Equal("WarningBrush", unreviewed.DotBrush);

        // A delivered run with no measured time says it finished: the header used to show nothing at all there.
        Assert.Equal("Completed", LiveHeaderState.From(Trex.Core.Sessions.SessionStatus.Complete, false, "").Label);
        Assert.Equal("", LiveHeaderState.From(null, false, "").Label);
    }

    [Fact]
    public void The_clock_reports_how_long_the_run_has_been_quiet()
    {
        var clock = new LiveActivityClock { QuietAfter = TimeSpan.FromSeconds(20) };
        clock.Work(true, Start);
        clock.Work(true, Start.AddSeconds(24));
        Assert.Equal(TimeSpan.FromSeconds(24), clock.QuietFor);
        Assert.True(clock.Stalled);
        clock.Event(Start.AddSeconds(24));
        Assert.Equal(TimeSpan.Zero, clock.QuietFor);
    }

    [AvaloniaFact]
    public void The_header_shows_the_step_counter_and_stop_while_working_and_settles_when_done()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-live-header-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var header = new LiveActivityHeader(workspace);
        try
        {
            header.Apply(true, false, Trex.Core.Sessions.SessionStatus.Running, "", "Editing HomeLiveView.cs", 12, TimeSpan.FromSeconds(102), TimeSpan.FromSeconds(2));
            Assert.True(header.IsVisible);
            Assert.Equal("Working", header.StateText);
            Assert.Equal("Editing HomeLiveView.cs", header.StepText);
            Assert.Equal("01:42", header.ClockText);
            // No counter while it runs: a number with no total reads as progress and is not one.
            Assert.Equal("", header.CounterText);
            // The header carries nothing pressable: the one Stop is in the composer.
            Assert.Empty(header.GetVisualDescendants().OfType<Button>());
            // The dot moves only where the machine allows animation: with client-area animations off on Windows, or Reduce Motion on
            // macOS, the product holds it still at exactly 1, and that is the honest reading on such a runner. The rule is asserted
            // both ways, from the same setting the header reads, so it holds on every platform.
            Assert.Equal(MotionPreference.Enabled, header.Pulse != 1);
            Assert.Equal("", header.QuietText);

            var heardAt = new DateTimeOffset(2026, 12, 9, 2, 41, 0, TimeSpan.FromHours(2));
            // The header shows the viewer's local time, so the expectation is that instant rendered in this machine's zone rather than the
            // +02:00 the fixture is written in: pinning the offset tested the runner's zone, and a UTC runner read 00:41.
            var heardLocal = heardAt.ToLocalTime().ToString("HH:mm");
            header.Apply(true, true, Trex.Core.Sessions.SessionStatus.Running, "", "Editing HomeLiveView.cs", 12, TimeSpan.FromSeconds(140), TimeSpan.FromSeconds(64),
                lastHeard: "Edited HomeLiveView.cs", lastHeardAt: heardAt);
            Assert.Equal("Stalled", header.StateText);
            // No second duration in the sentence: the row above carries the clock for this wait.
            Assert.Equal($"No update since {heardLocal}: Edited HomeLiveView.cs.", header.QuietText);
            // A stalled run is not working, so nothing on the header says that it is.
            Assert.DoesNotContain("is working", header.TeamText);
            Assert.Equal(1, header.Pulse);

            header.Apply(false, false, Trex.Core.Sessions.SessionStatus.Complete, "2m 14s", "", 12, TimeSpan.Zero, TimeSpan.Zero);
            Assert.Equal("Completed in 2m 14s", header.StateText);
            Assert.Equal("", header.StepText);
            Assert.Equal("12 steps", header.CounterText);
            Assert.Equal("", header.QuietText);
            Assert.Equal("", header.ClockText);
            Assert.Empty(header.GetVisualDescendants().OfType<Button>());
            Assert.Equal(1, header.Pulse);
        }
        finally { workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Every_step_is_one_line_until_clicked_and_its_detail_opens_under_it()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-live-inline-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            // A chat opens on the simple view now (trial: the detailed tree was a wall of internal text), so this test turns the
            // detail on itself. What it checks is the tree, not which view a chat opens on.
            workspace.Settings.ShowDetailedActivity = true;
            var session = new Session { Status = SessionStatus.Running, Request = "Inline detail" };
            for (var index = 0; index < 3; index++)
                RuntimeEvents.Append(session, new()
                {
                    Kind = RuntimeEventKind.CommandCompleted, NativeType = "command", NativeId = "cmd-" + index,
                    Title = "dotnet test --filter " + index, Command = "dotnet test --filter " + index, ExitCode = 0, Seconds = 3,
                    Agent = "Builder", RunId = "run-1", Source = RuntimeEventSource.Provider,
                });
            workspace.ShowSession(session);
            var view = new HomeLiveView(main, () => { });
            var host = new Window { Width = 900, Height = 700, Content = view };
            host.Show();
            view.Refresh();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(view.DetailsOpen);
            Assert.Equal(3, view.RealisedRows);
            Assert.Empty(view.GetVisualDescendants().OfType<RuntimeDetailsView>());
            // A click on the line opens its detail directly under it; nothing else opens.
            var rows = view.GetVisualDescendants().OfType<Button>().Where(item => item.Classes.Contains("activity-step")).ToArray();
            Assert.Equal(3, rows.Length);
            rows[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var details = view.GetVisualDescendants().OfType<RuntimeDetailsView>().Where(item => item.IsVisible).ToArray();
            Assert.Single(details);
            Assert.Contains("dotnet test --filter 1", details[0].GetVisualDescendants().OfType<SelectableTextBlock>().Select(item => item.Text ?? ""));
            var timeline = (Panel)rows[1].Parent!;
            Control hosted = details[0];
            while (hosted.Parent is Control parent && parent != timeline) hosted = parent;
            Assert.Equal(timeline.Children.IndexOf(rows[1]) + 1, timeline.Children.IndexOf(hosted));
            host.Close();
        }
        finally { main.Close(); }
    }

    [AvaloniaFact]
    public void A_running_activity_row_gives_no_room_to_a_sprite()
    {
        // The dinosaur used to sit in a third column of the running row, and every other row carried the empty column
        // for it. The row is text only now: two columns, the bullet and the line, and nothing reserving space.
        var root = Path.Combine(Path.GetTempPath(), "trex-live-nosprite-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            // A chat opens on the simple view now (trial: the detailed tree was a wall of internal text), so this test turns the
            // detail on itself. What it checks is the tree, not which view a chat opens on.
            workspace.Settings.ShowDetailedActivity = true;
            var session = new Session { Status = SessionStatus.Running, Request = "No sprite" };
            RuntimeEvents.Append(session, new()
            {
                Kind = RuntimeEventKind.ToolStarted, NativeType = "tool", NativeId = "tool-0",
                Title = "Step 0", Agent = "Builder", RunId = "run-1", Source = RuntimeEventSource.Provider,
            });
            workspace.ShowSession(session);
            var view = new HomeLiveView(main, () => { });
            var host = new Window { Width = 900, Height = 700, Content = view };
            host.Show();
            view.Refresh();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(view.DetailsOpen);
            var rows = view.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("activity-step")).ToArray();
            Assert.NotEmpty(rows);
            foreach (var row in rows)
            {
                var head = row.GetVisualDescendants().OfType<Grid>().FirstOrDefault();
                Assert.NotNull(head);
                Assert.Equal(2, head!.ColumnDefinitions.Count);
            }
            host.Close();
        }
        finally { main.Close(); }
    }

    [AvaloniaFact]
    public void The_answer_is_on_the_screen_while_it_arrives_and_after_the_run_finishes()
    {
        // The engine keeps the text a call streamed until the next call starts, so one block serves both halves of a run.
        // What this pins is that the words are on the screen at both ends, not a summary of tokens and timings.
        var root = Path.Combine(Path.GetTempPath(), "trex-live-answer-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            var session = new Session
            {
                Status = SessionStatus.Running, Request = "Write a two-line poem about the sea.",
                PartialResponse = "The sea keeps its own time,\nand gives none of it back.",
            };
            workspace.ShowSession(session);
            var view = new HomeLiveView(main, () => { });
            var host = new Window { Width = 900, Height = 700, Content = view };
            host.Show();
            view.Refresh();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Contains(view.GetVisualDescendants().OfType<SelectableTextBlock>(),
                item => item.IsVisible && (item.Inlines?.Text ?? "").Contains("The sea keeps its own time"));

            session.Status = SessionStatus.Complete;
            view.Refresh();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Contains(view.GetVisualDescendants().OfType<SelectableTextBlock>(),
                item => item.IsVisible && (item.Inlines?.Text ?? "").Contains("and gives none of it back"));

            session.PartialResponse = "";
            view.Refresh();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<SelectableTextBlock>(),
                item => item.IsVisible && (item.Inlines?.Text ?? "").Contains("The sea keeps its own time"));
            host.Close();
        }
        finally { main.Close(); }
    }

    [Fact]
    public void A_wall_of_detail_folds_and_a_line_does_not()
    {
        Assert.False(RuntimeDetailsView.DetailFolds("Editing HomeLiveView.cs"));
        Assert.False(RuntimeDetailsView.DetailFolds("Two lines\nare still a line"));
        Assert.True(RuntimeDetailsView.DetailFolds(string.Join('\n', Enumerable.Repeat("Capability: yes, but T-Rex cannot see it happen.", 14))));
    }

    [Fact]
    public void A_finished_run_with_no_text_says_so_instead_of_leaving_the_area_blank()
    {
        Assert.Equal("This run finished without an answer. The agent reported 9,454 tokens over 12 steps, so it did run.",
            HomeLiveView.NoAnswerLine("9,454 tokens", 12));
        // Nothing reported is not evidence the run did anything: an empty area is honest, an invented count is not.
        Assert.Equal("", HomeLiveView.NoAnswerLine("", 12));
        Assert.Equal("", HomeLiveView.NoAnswerLine(HomeRunDetail.NotReported, 12));
    }

    [AvaloniaFact]
    public void A_long_session_realises_a_bounded_window_and_offers_the_rest()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-live-window-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            // A chat opens on the simple view now (trial: the detailed tree was a wall of internal text), so this test turns the
            // detail on itself. What it checks is the tree, not which view a chat opens on.
            workspace.Settings.ShowDetailedActivity = true;
            var session = new Session { Status = SessionStatus.Running, Request = "Long run" };
            for (var index = 0; index < 200; index++)
                RuntimeEvents.Append(session, new()
                {
                    Kind = RuntimeEventKind.ToolStarted, NativeType = "tool", NativeId = "tool-" + index,
                    Title = "Step " + index, Agent = "Builder", RunId = "run-1", Source = RuntimeEventSource.Provider,
                });
            var expected = HomeLiveProjection.Build(session, false).Steps.Length;
            Assert.True(expected > HomeLiveView.RealisedRowLimit, "The fixture must exceed the realised window.");

            workspace.ShowSession(session);
            var view = new HomeLiveView(main, () => { });
            view.Refresh();

            Assert.True(view.DetailsOpen);
            Assert.Equal(HomeLiveView.RealisedRowLimit, view.RealisedRows);
            Assert.Equal("Show all " + expected + " steps", view.ShowAllLabel);

            view.ToggleShowAll();
            Assert.Equal(expected, view.RealisedRows);
            Assert.Equal("Show the last " + HomeLiveView.RealisedRowLimit + " steps", view.ShowAllLabel);

            view.ToggleShowAll();
            Assert.Equal(HomeLiveView.RealisedRowLimit, view.RealisedRows);
        }
        finally { main.Close(); }
    }

    [AvaloniaFact]
    public void An_unchanged_activity_refresh_does_no_child_work()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-activity-key-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            workspace.ShowSession(new Session { Id = "session-key", Status = SessionStatus.Running, Request = "Keys" });
            var view = new RuntimeActivityView(main, compact: true);
            view.Refresh();
            var after = view.FullRefreshes;
            view.Refresh();
            view.Refresh();
            Assert.Equal(after, view.FullRefreshes);
        }
        finally { main.Close(); }
    }
}
