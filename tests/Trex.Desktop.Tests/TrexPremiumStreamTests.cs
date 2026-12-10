using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Exercises the real request engine with an in-process synthetic adapter, without provider or process calls.</summary>
public sealed class TrexPremiumStreamTests
{
    [AvaloniaFact]
    public async Task Continued_conversation_exposes_previous_task_evidence_from_storage()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-home-history-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var earlier = new Session { Projectless = true, Request = "First saved request", Status = SessionStatus.Complete,
            Outcome = new Outcome { Reason = "First saved answer" } };
        RuntimeEvents.Append(earlier, new() { Kind = RuntimeEventKind.ToolCompleted, Agent = "Fixture agent", Title = "Verified fixture tool" });
        for (var index = 0; index < 30; index++)
            RuntimeEvents.Append(earlier, new() { Kind = RuntimeEventKind.ToolCompleted, Title = $"Saved operation {index}" });
        core.Sessions.Save(earlier);
        var workspace = new Workspace(core);
        var window = new MainWindow(workspace);
        try
        {
            window.Show(); window.Navigate("home");
            workspace.ShowSession(new Session { Projectless = true, ContinuedFrom = earlier.Id, Request = "Second saved request" });
            await Settle(window);
            var page = window.Page<HomePage>("home").View;
            // One collapsed "Technical details" toggle (no stack of nested chevrons) holds the saved steps of the earlier turn.
            var details = Assert.Single(page.GetVisualDescendants().OfType<Expander>(), item =>
                Equals(item.Tag, earlier.Id) && Equals(item.Header, "Technical details"));
            Assert.False(details.IsExpanded, "technical details start collapsed when nothing failed");
            details.IsExpanded = true;
            await Settle(window);
            Assert.Contains(details.GetVisualDescendants().OfType<TextBlock>(), item => item.Text == "Steps");
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), item => item.Text?.Contains("Verified fixture tool") == true);
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), item => item.Text?.Contains("Saved operation 29") == true);
            Assert.Empty(details.GetVisualDescendants().OfType<Expander>()); // no expander inside it
            Assert.Contains(page.GetVisualDescendants().OfType<SelectableTextBlock>(), item =>
                string.Concat(item.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text)) == "First saved answer");
        }
        finally { window.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Long_engine_stream_keeps_expanded_details_draft_focus_reading_and_real_approval()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-premium-long-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        core.Settings.EnabledAgents = ["premium-fixture"]; core.Settings.ActiveJobTeam = "";
        var adapter = new StreamAdapter(core.Platform);
        var adapters = (List<IAgentAdapter>)core.Registry.Adapters; adapters.Clear(); adapters.Add(adapter);
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace) { Width = 1200, Height = 750 };
        try
        {
            main.Navigate("home"); main.Show(); await Settle(main);
            var request = string.Join('\n', Enumerable.Repeat("Explain this local demonstration. تحقق من الأدلة.", 70));
            Assert.True(await workspace.StartAsync(request, agentIds: [adapter.Id], mode: ChatMode.Ask));
            await Until(main, () => adapter.Invocation is not null);
            for (var index = 0; index < 100; index++) adapter.Emit(new(ActivityKind.Status, "Inspect file")
            { EventKind = RuntimeEventKind.FileRead, Path = "src/File" + index + ".cs", Id = "file-" + index });
            await Settle(main, 20);
            var page = main.Page<HomePage>("home");
            var live = page.View.GetVisualDescendants().OfType<HomeLiveView>().Single();
            if (!live.DetailsOpen) live.ToggleDetails();
            await Settle(main, 5);
            Assert.True(live.DetailsOpen);
            // The newest step shows its detail inline; older steps stay one line, so there is exactly one detail block.
            Assert.Single(live.GetVisualDescendants().OfType<RuntimeDetailsView>());
            var follow = page.View.GetVisualDescendants().OfType<FollowScrollView>().Single(item => item.Name == "ConversationFollow");
            Assert.True(follow.IsFollowing);
            page.SetRequest("Unsent mixed draft — مراجعة");
            var composer = page.View.GetVisualDescendants().OfType<TextBox>().Single(item => item.Text == "Unsent mixed draft — مراجعة");
            Assert.True(composer.IsFocused);
            // The reader leaves the end with the wheel: input is what makes a place theirs, so the test drives the control rather than
            // assigning the offset behind the app's back.
            var atEnd = follow.Scroll.Offset.Y;
            var overConversation = follow.Scroll.TranslatePoint(new Point(follow.Scroll.Bounds.Width / 2, 20), main);
            Assert.NotNull(overConversation);
            main.MouseMove(overConversation!.Value);
            for (var notch = 0; notch < 4; notch++) main.MouseWheel(overConversation.Value, new Vector(0, 1));
            await Settle(main);
            var reading = follow.Scroll.Offset.Y;
            Assert.False(follow.IsFollowing);
            Assert.True(reading < atEnd - 1, $"the wheel left the view at the end: {reading:F0} of {atEnd:F0}");
            Assert.True(reading > 1, $"the wheel took the view to the top, which is not above the end: {reading:F0}");
            for (var index = 0; index < 10; index++) adapter.Emit(new(ActivityKind.ToolStarted, "Operation " + index)
            { EventKind = RuntimeEventKind.ToolStarted, Id = "operation-" + index });
            await Settle(main, 20);
            var firstOperation = ActivityRows().First();
            // A running row also carries the live clock, so the row reads "Running · 00:01" while it works.
            Assert.StartsWith("Calling Operation 0", AutomationProperties.GetName(firstOperation));
            for (var index = 10; index < 200; index++) adapter.Emit(new(ActivityKind.ToolStarted, "Operation " + index)
            { EventKind = RuntimeEventKind.ToolStarted, Id = "operation-" + index });
            await Settle(main, 25);
            // The realised window is bounded to the newest steps; older steps stay behind the "show all" affordance.
            Assert.Equal(HomeLiveView.RealisedRowLimit, ActivityRows().Count());
            Assert.Equal(Enumerable.Range(200 - HomeLiveView.RealisedRowLimit, HomeLiveView.RealisedRowLimit).Select(index => $"Calling Operation {index} · Running"),
                ActivityRows().Select(AutomationProperties.GetName)
                    .Select(name => name is null ? null : string.Join(" · ", name.Split(" · ").Take(2))));
            var newestOperation = ActivityRows().Last();
            adapter.Emit(new(ActivityKind.ToolFinished, "Operation 199 finished")
            { EventKind = RuntimeEventKind.ToolCompleted, Id = "operation-199" });
            await Until(main, () => AutomationProperties.GetName(newestOperation) == "Called Operation 199 · Recorded");
            newestOperation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle(main);
            var timeline = Assert.IsAssignableFrom<Panel>(newestOperation.Parent);
            var evidence = Assert.IsType<ContentControl>(timeline.Children[timeline.Children.IndexOf(newestOperation) + 1]);
            Assert.IsType<RuntimeDetailsView>(evidence.Content);
            newestOperation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!live.DetailsOpen) live.ToggleDetails(); Assert.True(live.DetailsOpen); Assert.Single(live.GetVisualDescendants().OfType<RuntimeDetailsView>());
            Assert.True(composer.IsFocused); Assert.Equal("Unsent mixed draft — مراجعة", composer.Text);
            Assert.InRange(follow.Scroll.Offset.Y, reading - 1, reading + 1); Assert.True(follow.JumpToLatestButton.IsVisible);
            follow.JumpToLatestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle(main);
            // A capture is taken in the app's dark theme, the one a new install opens in. The send is backdated and the
            // run carries the usage an agent reports, so the fixed column has real-shaped numbers to show; both are
            // capture devices, not app behaviour, and are only applied when a capture is being written.
            if (Environment.GetEnvironmentVariable("TREX_PREMIUM_VISUAL_OUTPUT") is { Length: > 0 })
            {
                Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
                // Mid-run the engine has not recorded a run yet, so the capture carries the usage the agent is reporting.
                if (workspace.Session is { } captured && captured.Runs.Count == 0)
                    captured.Runs.Add(new RunRecord { Agent = adapter.Name, Provider = adapter.Provider, Usage = adapter.ReportedUsage });
                // A request that has really been running for over a minute, so the clock and the average in the capture sit
                // where a long request puts them and the header and the column read the same elapsed time. The wait is a
                // capture device: it only happens when a capture is being written.
                var seconds = int.TryParse(Environment.GetEnvironmentVariable("TREX_PREMIUM_VISUAL_HOLD"), out var asked) ? asked : 65;
                var hold = DateTimeOffset.UtcNow;
                while (workspace.IsRunning && DateTimeOffset.UtcNow - hold < TimeSpan.FromSeconds(seconds)) await Task.Delay(500);
                await Settle(main);
            }
            Capture(main, "home-long-running-working");
            main.MouseMove(overConversation.Value);
            for (var notch = 0; notch < 4; notch++) main.MouseWheel(overConversation.Value, new Vector(0, 1));
            await Settle(main);
            var readingAtApproval = follow.Scroll.Offset.Y;
            Assert.False(follow.IsFollowing);
            Assert.True(readingAtApproval < follow.Scroll.Extent.Height - follow.Scroll.Viewport.Height - 1,
                $"the wheel did not leave the end: {readingAtApproval:F0} of {follow.Scroll.Extent.Height - follow.Scroll.Viewport.Height:F0}");
            var approval = workspace.RequestApprovalAsync(new ApprovalRequest("Review local access", "Synthetic scope: local read-only fixture. No account or network access.", [adapter.Name]), CancellationToken.None);
            await Until(main, () => workspace.PendingApprovals.Count == 1); await Settle(main, 20);
            Assert.False(approval.IsCompleted);
            // The live view states that an approval is pending while the engine keeps working; the request itself is a real approval card.
            Assert.Contains(live.GetVisualDescendants().OfType<TextBlock>(), item => item.Text?.Contains("An approval is pending while other work continues") == true);
            Assert.Contains(live.GetVisualDescendants().OfType<TextBlock>(), item => item.Text == "Needs your approval");
            Assert.Contains(page.View.GetVisualDescendants().OfType<TextBlock>(), item => item.Text == "Review local access");
            Assert.True(composer.IsFocused); Assert.InRange(follow.Scroll.Offset.Y, readingAtApproval - 1, readingAtApproval + 1);
            follow.JumpToLatestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle(main);
            Assert.True(follow.IsFollowing); Capture(main, "home-long-running");
            live.ToggleDetails(); await Settle(main); Capture(main, "home-waiting");
            workspace.ResolveApproval(workspace.PendingApprovals.Single().Id, false);
            Assert.Equal(ApprovalDecision.Deny, await approval); await Settle(main, 20);
            adapter.Emit(new(ActivityKind.ToolFinished, "Local tool failed") { EventKind = RuntimeEventKind.ToolCompleted, Id = "tool-failure", ExitCode = 2 });
            await Settle(main, 20); Capture(main, "home-tool-failed");
            adapter.Emit(new(ActivityKind.Status, "Recovery checkpoint saved") { EventKind = RuntimeEventKind.Retry, Id = "checkpoint" });
            adapter.Emit(new(ActivityKind.ToolStarted, "Fallback operation begins") { EventKind = RuntimeEventKind.SubAgentStarted, ChildAgent = "Local fallback fixture", Id = "fallback" });
            await Settle(main, 20); Capture(main, "home-fallback");
            var completedEngine = workspace.Engine!;
            live.ToggleDetails(); await Settle(main); adapter.Complete(); await Until(main, () => !workspace.IsRunning);
            var completedToolCount = workspace.Session!.BudgetToolEvents;
            var lateStateChanges = 0;
            completedEngine.AgentChanged += _ => lateStateChanges++;
            adapter.Emit(new(ActivityKind.ToolStarted, "Stale callback after completion") { Id = "late-tool" });
            adapter.Invocation!.OnProcessStarted?.Invoke(123456);
            Assert.Equal(completedToolCount, workspace.Session.BudgetToolEvents);
            Assert.Equal(0, lateStateChanges);
            if (!live.DetailsOpen) live.ToggleDetails(); Assert.True(live.DetailsOpen);
            Assert.DoesNotContain(live.GetVisualDescendants().OfType<Button>(), item => AutomationProperties.GetName(item) == "View activity");
            var evidenceButton = live.GetVisualDescendants().OfType<Button>().Single(item => AutomationProperties.GetName(item)?.Contains("Local tool failed") == true);
            evidenceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle(main);
            Assert.Contains(live.GetVisualDescendants().OfType<RuntimeDetailsView>(), item => item.IsVisible);

            IEnumerable<Button> ActivityRows() => live.GetVisualDescendants().OfType<Button>()
                .Where(item => AutomationProperties.GetName(item)?.Contains("Operation ", StringComparison.Ordinal) == true);
        }
        finally { adapter.Complete(); workspace.Cancel(); await Settle(main); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Saved_state_matrix_renders_at_compact_and_wide_scaled_light_dark_contrast_sizes()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-premium-matrix-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var adapters = (List<IAgentAdapter>)core.Registry.Adapters; adapters.Clear();
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        var page = new HomePage(main);
        var scaleHost = new LayoutTransformControl { Child = page.View };
        var host = new Window { Width = 1100, Height = 900, Content = scaleHost };
        var oldTheme = Application.Current!.RequestedThemeVariant;
        host.Show();
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark, App.HighContrast })
            foreach (var scale in new[] { 1.25, 1.5 })
            foreach (var width in new[] { 720, 1280 })
            foreach (var status in new[] { SessionStatus.WaitingForApproval, SessionStatus.Failed, SessionStatus.CompleteWithFallback })
            {
                Application.Current.RequestedThemeVariant = theme; host.Width = width;
                scaleHost.LayoutTransform = new ScaleTransform(scale, scale);
                var session = new Session { Title = "Synthetic saved-state review", Request = "Inspect the retained task result. مراجعة النتيجة.", Status = status };
                RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.FileRead, Source = RuntimeEventSource.Synthetic, Agent = "Local review engineer", Path = "src/Module.cs", RunId = "matrix" });
                RuntimeEvents.Append(session, new() { Kind = status == SessionStatus.Failed ? RuntimeEventKind.Error : status == SessionStatus.WaitingForApproval ? RuntimeEventKind.ApprovalRequired : RuntimeEventKind.TaskCompleted,
                    Source = RuntimeEventSource.Synthetic, Agent = "Local review engineer", Title = "Synthetic saved task evidence", RunId = "matrix" });
                workspace.ShowSession(session); await Settle(host);
                Assert.Contains(page.View.GetVisualDescendants().OfType<HomeLiveView>(), item => item.Bounds.Width > 0);
                Assert.All(page.View.GetVisualDescendants().OfType<TextBox>(), item => Assert.True(double.IsFinite(item.Bounds.Width)));
                Capture(host, $"matrix-{theme.Key}-{scale:0.00}-{width}-{status}");
            }
        }
        finally { Application.Current.RequestedThemeVariant = oldTheme; host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Waited_on_you_on_the_real_column_changes_between_ticks_while_an_approval_waits()
    {
        // The tester's screen: at 28 s of waiting the column read 00:16 and at 88 s it still read 00:16. This drives the real column inside the real
        // window with a real run and a real pending approval, and reads the text the column renders, twice, with the clock moving between.
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-waited-tick-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        core.Settings.EnabledAgents = ["premium-fixture"]; core.Settings.ActiveJobTeam = "";
        var adapter = new StreamAdapter(core.Platform);
        var adapters = (List<IAgentAdapter>)core.Registry.Adapters; adapters.Clear(); adapters.Add(adapter);
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace) { Width = 1200, Height = 750 };
        try
        {
            main.Navigate("home"); main.Show(); await Settle(main);
            Assert.True(await workspace.StartAsync("Explain this local demonstration.", agentIds: [adapter.Id], mode: ChatMode.Ask));
            await Until(main, () => adapter.Invocation is not null);
            var approval = workspace.RequestApprovalAsync(new ApprovalRequest("Review local access", "Synthetic scope.", [adapter.Name]), CancellationToken.None);
            await Until(main, () => workspace.PendingApprovals.Count == 1);
            // What the engine does for an approval it asks itself: its coordinator moves the ledger to Waiting (RefreshTimingPhase).
            lock (workspace.Session!) TaskTiming.Transition(workspace.Session!, TaskTimingPhase.Waiting);
            var column = main.GetVisualDescendants().OfType<RunStatsColumn>().Single();
            // The column redraws on a one-second tick, so wait for it to have drawn the wait once rather than assuming that tick lands
            // inside a fixed number of layout passes: on a loaded runner the first tick arrives after the passes do. Every assertion below
            // is unchanged; only the wait for that first tick is bounded.
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (column.WaitedText.Length == 0 && DateTime.UtcNow < deadline) await Settle(main, 10);
            var first = column.WaitedText;
            await Settle(main, 130);
            var second = column.WaitedText;
            workspace.ResolveApproval(workspace.PendingApprovals.Single().Id, false);
            await approval;
            adapter.Complete();
            Assert.True(first.Length > 0, $"The column printed no 'Waited on you' while the approval was pending. visible={column.IsVisible} time='{column.TimeText}' phase={workspace.Session?.Timing?.Phase} waitedSecs={workspace.Session?.Timing?.PhaseSeconds.GetValueOrDefault(TaskTimingPhase.Waiting)} status={workspace.Session?.Status} running={workspace.IsRunning} awaits={workspace.OpenChatAwaitsThePerson}");
            Assert.NotEqual(first, second);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaTheory]
    [InlineData(ChatMode.Ask)]
    [InlineData(ChatMode.Build)]
    public async Task The_Stop_button_stops_a_run_that_is_parked_on_an_approval(ChatMode mode)
    {
        // The tester pressed Stop three ways while an approval card was up and nothing happened: status stayed running, no Interrupted/Stopping event.
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-stop-parked-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        core.Settings.EnabledAgents = ["premium-fixture"]; core.Settings.ActiveJobTeam = "";
        var adapter = new StreamAdapter(core.Platform);
        var adapters = (List<IAgentAdapter>)core.Registry.Adapters; adapters.Clear(); adapters.Add(adapter);
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace) { Width = 1200, Height = 750 };
        try
        {
            main.Navigate("home"); main.Show(); await Settle(main);
            Assert.True(await workspace.StartAsync("Explain this local demonstration.", agentIds: [adapter.Id], mode: mode));
            await Until(main, () => adapter.Invocation is not null);
            var approval = workspace.RequestApprovalAsync(new ApprovalRequest("Review local access", "Synthetic scope.", [adapter.Name]), CancellationToken.None);
            await Until(main, () => workspace.PendingApprovals.Count == 1);
            Button? Stop() => main.GetVisualDescendants().OfType<Button>().FirstOrDefault(item => AutomationProperties.GetName(item) == "Stop this run");
            Assert.NotNull(Stop());
            Stop()!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle(main, 20);
            // Build mode asks first: the confirmation must be on screen and answerable, not hidden behind the approval.
            if (main.Dialogs.IsOpen) main.Dialogs.ActionButtons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle(main, 40);
            var status = workspace.Session?.Status;
            Assert.True(status is SessionStatus.Stopping or SessionStatus.Cancelled or SessionStatus.Interrupted,
                $"Stop did nothing: status={status} dialogOpen={main.Dialogs.IsOpen} pending={workspace.PendingApprovals.Count} running={workspace.IsRunning}");
            adapter.Complete();
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Deterministic_engine_stream_preserves_original_evidence_and_captures_running_Home()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-premium-stream-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        core.Settings.ActiveJobTeam = "";
        core.Settings.EnabledAgents = ["premium-fixture"];
        var adapter = new StreamAdapter(core.Platform);
        var adapters = (List<IAgentAdapter>)core.Registry.Adapters;
        adapters.Clear();
        adapters.Add(adapter);
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Width = 1440, Height = 1000 };
        try
        {
            main.Navigate("home"); main.Show();
            await Settle(main);
            Capture(main, "home-idle");
            Assert.True(await workspace.StartAsync("Explain this local demonstration. Keep all work on this computer.", agentIds: [adapter.Id], mode: ChatMode.Ask));
            await Until(main, () => adapter.Invocation is not null);
            Assert.True(workspace.IsRunning);
            for (var index = 0; index < 8; index++) adapter.Emit(new(ActivityKind.Status, "Read project file")
            {
                EventKind = RuntimeEventKind.FileRead, Id = "file-" + index, Path = "src/Module" + index + ".cs",
                Detail = "Observed synthetic file inspection. مراجعة الملف الحالي.",
            });
            adapter.Emit(new(ActivityKind.ToolStarted, "dotnet test --no-restore") { EventKind = RuntimeEventKind.CommandStarted, Id = "command-one", Surface = AgentSurface.Terminal });
            var live = main.GetVisualDescendants().OfType<HomeLiveView>().Single();
            // The row is headlined by what the command did to the project, not by the shell line, so the label comes from the same
            // helper the view uses. Matching the raw command here would only pass while the feed still printed shell lines.
            var commandLabel = HomeLiveView.PlainCommand("dotnet test --no-restore", "");
            Button? CommandRow() => live.GetVisualDescendants().OfType<Button>().FirstOrDefault(item =>
                AutomationProperties.GetName(item)?.Contains(commandLabel, StringComparison.Ordinal) == true);
            if (!live.DetailsOpen) live.ToggleDetails();
            await Until(main, () => CommandRow() is not null);
            var runningRow = Assert.IsType<Button>(CommandRow());
            if (!live.DetailsOpen) live.ToggleDetails(); Assert.True(live.DetailsOpen);
            Assert.True(workspace.IsRunning);
            Assert.Contains("· Running", AutomationProperties.GetName(runningRow));
            var download = core.Downloads.RegisterExternalOperation("stream-fixture", "Fixture setup", "Test download activity",
                "Test fixture", new Uri("https://example.invalid/fixture"), null, Path.Combine(core.Platform.Paths.DataRoot, "fixture"));
            Button? DownloadRow() => live.GetVisualDescendants().OfType<Button>().FirstOrDefault(item =>
                AutomationProperties.GetName(item)?.Contains("App download · Fixture setup", StringComparison.Ordinal) == true);
            await Until(main, () => DownloadRow() is not null);
            var downloadRow = Assert.IsType<Button>(DownloadRow());
            Assert.EndsWith("Installing", AutomationProperties.GetName(downloadRow));
            download.Cancelled();
            await Until(main, () => AutomationProperties.GetName(downloadRow)?.EndsWith("· Fixture setup · Cancelled", StringComparison.Ordinal) == true);
            Assert.Same(downloadRow, DownloadRow());
            // The line's text carries its verb now, so the label is found by what it says rather than by child position.
            var runningLabel = runningRow.GetVisualDescendants().OfType<TextBlock>().Single(item => item.Text == "Running " + commandLabel);
            if (TextShimmer.MotionEnabled)
            {
                var brush = Assert.IsType<LinearGradientBrush>(runningLabel.Foreground);
                var position = brush.StartPoint;
                Capture(main, "home-command-shimmer-one");
                await Settle(main, 15);
                Assert.NotEqual(position, brush.StartPoint);
                Capture(main, "home-command-shimmer-two");
            }
            for (var index = 0; index < 20; index++) adapter.Emit(new(ActivityKind.Output, "Synthetic command output line " + index)
            { EventKind = RuntimeEventKind.CommandOutput, Id = "command-one", Surface = AgentSurface.Terminal });
            adapter.Emit(new(ActivityKind.ToolStarted, "Fixture tool") { EventKind = RuntimeEventKind.ToolStarted, Id = "parallel-tool" });
            adapter.Emit(new(ActivityKind.ToolFinished, "dotnet test --no-restore") { EventKind = RuntimeEventKind.CommandCompleted, Id = "command-one", ExitCode = 0, Surface = AgentSurface.Terminal });
            adapter.Emit(new(ActivityKind.ToolStarted, "Verify retained-event presentation") { EventKind = RuntimeEventKind.TestStarted, Id = "test-one" });
            await Settle(main, 20);
            Assert.Same(runningRow, CommandRow());
            // Finding 222: a successful command has no exit code on screen; the row says what happened instead.
            Assert.EndsWith("Recorded", AutomationProperties.GetName(runningRow));
            Assert.DoesNotContain("Exit", AutomationProperties.GetName(runningRow));
            Assert.IsNotType<LinearGradientBrush>(runningLabel.Foreground);
            Capture(main, "home-running");
            var session = Assert.IsType<Session>(workspace.Session);
            var retained = RuntimeEvents.Snapshot(session);
            Assert.Equal(8, retained.Count(item => item.Kind == RuntimeEventKind.FileRead && item.Source == RuntimeEventSource.Synthetic));
            Assert.Equal(20, retained.Count(item => item.Kind == RuntimeEventKind.CommandOutput));
            Assert.Contains(retained, item => item.Kind == RuntimeEventKind.CommandCompleted && item.ExitCode == 0);
            Assert.All(retained.Where(item => item.Source == RuntimeEventSource.Synthetic), item => Assert.False(string.IsNullOrWhiteSpace(item.Id)));
            Assert.Equal(retained.Length, retained.Select(item => item.Id).Distinct().Count());
            Assert.Contains(main.GetVisualDescendants().OfType<TextBox>(), item => item.AcceptsReturn && item.IsEnabled);
            adapter.Complete();
            await Until(main, () => !workspace.IsRunning);
            await Settle(main);
            Capture(main, "home-completed");
            Assert.Contains(RuntimeEvents.Snapshot(session), item => item.Kind == RuntimeEventKind.AgentCompleted);
            var saved = Assert.IsType<Session>(core.Sessions.Load(session.Id));
            Assert.Equal(new[] { "Installing", "Cancelled" }, RuntimeEvents.Snapshot(saved)
                .Where(item => item.Kind == RuntimeEventKind.DownloadChanged).Select(item => item.State));
        }
        finally
        {
            adapter.Complete(); workspace.Cancel();
            await Settle(main);
            main.Close(); workspace.Shutdown();
        }
    }

    private static async Task Until(Window host, Func<bool> condition)
    {
        for (var index = 0; index < 1000 && !condition(); index++) await Settle(host, 1);
        Assert.True(condition(), "The deterministic engine did not reach the expected state.");
    }

    private static async Task Settle(Window host, int rounds = 6)
    {
        for (var index = 0; index < rounds; index++) { host.UpdateLayout(); Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
    }

    private static void Capture(Window host, string name)
    {
        var output = Environment.GetEnvironmentVariable("TREX_PREMIUM_VISUAL_OUTPUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var phase = Environment.GetEnvironmentVariable("TREX_PREMIUM_VISUAL_PHASE") ?? "current";
        // Startup/discovery callbacks may replace chip content after the last awaited settle.
        // Arrange that content before asking the headless compositor for its frame.
        Dispatcher.UIThread.RunJobs();
        host.InvalidateMeasure();
        host.UpdateLayout();
        using var bitmap = host.CaptureRenderedFrame();
        Assert.NotNull(bitmap);
        bitmap.Save(Path.Combine(output, phase + "-" + name + ".png"), PngBitmapEncoderOptions.Default);
    }

    private sealed class StreamAdapter(IPlatformService platform) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        private readonly TaskCompletionSource _finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public AgentInvocation? Invocation { get; private set; }
        /// <summary>What this fixture reports as usage: the tokens and cost an agent claims, or null when it reports none.</summary>
        public UsageReport? ReportedUsage { get; set; } = new() { InputTokens = 8120, OutputTokens = 4360, CostUsd = 0.42m, Source = "premium-fixture" };
        public override string Id => "premium-fixture";
        public override string Name => "Local review engineer";
        public override string Provider => "Deterministic local fixture";
        public override string Description => "In-process synthetic stream. No AI provider or external process.";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.ReadFiles, Capability.Planning, Capability.Testing, Capability.Skills };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override string DataDestination(string? model) => "In-process synthetic fixture";
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = Id, Name = Name, Status = AgentStatus.Supported, Path = "in-process-fixture", Version = "1.0.0" };
        public override Task<AgentDetection> CheckHealthAsync(AgentDetection detection, CancellationToken cancellationToken) => Task.FromResult(detection);
        public void Emit(AgentActivity activity) => Invocation!.OnActivity?.Invoke(activity with { Source = RuntimeEventSource.Synthetic });
        public void Complete() => _finish.TrySetResult();
        public override async Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        {
            Invocation = invocation;
            await _finish.Task.WaitAsync(cancellationToken);
            return new()
            {
                Outcome = RunOutcome.Ok, Text = "Synthetic local demonstration complete. No AI provider ran.",
                ReportedModel = "synthetic-review-model", ExitCode = 0, Usage = ReportedUsage,
            };
        }
    }
}
