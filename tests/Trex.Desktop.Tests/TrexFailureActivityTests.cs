using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Media.Imaging;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexFailureActivityTests
{
    [AvaloniaFact]
    public void Capture_failure_activity_review_when_requested()
    {
        var output = Environment.GetEnvironmentVariable("TREX_EXECUTION_VISUAL_OUTPUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var original = Application.Current!.RequestedThemeVariant;
        try
        {
            WithWindow((main, workspace) =>
            {
                var session = new Session { Mode = "build", Status = SessionStatus.Partial, Request = "Make this game faster on a slow laptop. Synthetic offline recovery fixture.", Title = "Optimize the game", PersistenceWarning = "Synthetic fixture: history storage is unavailable.", Outcome = new() { Headline = "Antigravity could not finish planning", Reason = "The provider stopped after initialization. The retained evidence does not establish the cause.", Seconds = 127.3, ElapsedSource = "Monotonic request" }, RecoveryCheckpoints = [new() { FailedAgent = "Antigravity", WriteInspectionRequired = true, State = "Needs file inspection", FileObservations = ["src/game.js: comparison unavailable"], CompletedTasks = ["Inspected project files"], NextAction = "Inspect observed changes before requesting continuation." }] };
                session.Runs.Add(new() { Agent = "Maker", Outcome = "Ok", Seconds = 4.2, Purpose = "Inspect game source" });
                session.Runs.Add(new() { Agent = "Antigravity", Provider = "Antigravity", Outcome = "Failed", Seconds = 127.3, Purpose = "Plan optimization" });
                RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.FileRead, Path = "src/game.js", Agent = "Maker", Title = "Read game source", Source = RuntimeEventSource.Synthetic });
                RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.SkillUsed, Title = "Skill supplied: Caveman General", Agent = "Antigravity", Source = RuntimeEventSource.Synthetic });
                RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, Provider = "Antigravity", NativeType = "initialize", Title = "{\"jsonrpc\":\"2.0\"}", Source = RuntimeEventSource.Synthetic });
                var command = RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.CommandCompleted, Command = "npm test", Title = "npm test", WorkingDirectory = "C:/fixture/game", Stdout = "Synthetic fixture: 12 checks passed.", Stderr = "Synthetic warning: frame timing not measured by unit tests.", ExitCode = 0, Seconds = 2.3, Agent = "Maker", Source = RuntimeEventSource.Synthetic });
                RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Error, Provider = "Antigravity", Agent = "Antigravity", RunId = "failure", NativeId = "failure", NativeType = "provider_failure", FailureStage = "Initialization completed; no turn completion observed", Title = "Antigravity could not finish planning", Detail = "Exit code 2; cause not established.", Diagnostics = "Synthetic offline boundary: initialization followed by process exit 2.", ExitCode = 2, Source = RuntimeEventSource.Synthetic });
                workspace.ShowSession(session);
                foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                foreach (var width in new[] { 900, 1280 })
                {
                    Application.Current.RequestedThemeVariant = theme; main.Width = width; main.Height = 900; workspace.SelectRuntimeEvent(""); main.SetPanelOpen(false);
                    Capture("recovery");
                    main.ShowSurface(WorkspaceSurface.Activity); Capture("activity");
                    workspace.SelectRuntimeEvent(command.Id); Capture("command-evidence");
                    void Capture(string name)
                    {
                        Avalonia.Threading.Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
                        using var frame = main.CaptureRenderedFrame(); Assert.NotNull(frame);
                        frame.Save(Path.Combine(output, name + "-" + theme + "-" + width + ".png"), PngBitmapEncoderOptions.Default);
                    }
                }
            });
        }
        finally { Application.Current.RequestedThemeVariant = original; }
    }
    [Fact]
    public void Explicit_same_incident_groups_nonadjacent_evidence_without_merging_other_operations()
    {
        RuntimeEvent Failure(string id, string run = "r") => new() { Kind = RuntimeEventKind.Error, Provider = "Antigravity", Agent = "Maker", RunId = run, NativeId = id, Title = "Antigravity could not start", Detail = "Initialization stopped" };
        var first = Failure("incident"); var last = Failure("incident");
        var groups = ActivityProjection.Build([first, new() { Kind = RuntimeEventKind.MemoryRead, Title = "Context retained" }, last, Failure("other"), Failure("incident", "other-run")]);
        Assert.Equal(4, groups.Count);
        Assert.Equal(new[] { first.Id, last.Id }, groups[0].Events.Select(item => item.Id));
    }

    [AvaloniaFact]
    public void Command_details_show_read_only_terminal_evidence_and_honest_missing_stream_metadata()
    {
        var events = new RuntimeEvent[] {
            new() { Kind = RuntimeEventKind.CommandStarted, NativeId = "cmd", Title = "npm test" },
            new() { Kind = RuntimeEventKind.CommandOutput, NativeId = "cmd", Detail = "fixture stdout and stderr" },
            new() { Kind = RuntimeEventKind.CommandCompleted, NativeId = "cmd", ExitCode = 2, Seconds = 2.3 } };
        var details = RuntimeActivityView.BuildDetails(Assert.Single(ActivityProjection.Build(events)), events[^1]);
        var host = new Window { Width = 500, Height = 700, Content = details }; host.Show(); host.UpdateLayout();
        try
        {
            var text = string.Join('\n', details.GetVisualDescendants().OfType<TextBlock>().Select(item => item.Text).Concat(details.GetVisualDescendants().OfType<SelectableTextBlock>().Select(item => item.Text)));
            Assert.Contains("Read-only command record", text); Assert.Contains("npm test", text); Assert.Contains("fixture stdout and stderr", text);
            Assert.Contains("Working directory not reported", text); Assert.Contains("Output (stream not reported)", text); Assert.Contains("Exit 2", text);
            Assert.Contains(details.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Copy command");
            Assert.DoesNotContain(details.GetVisualDescendants().OfType<TextBox>(), box => !box.IsReadOnly);
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public void Reported_command_streams_and_failure_stage_remain_distinct()
    {
        var item = new RuntimeEvent { Kind = RuntimeEventKind.CommandCompleted, Title = "Command finished", Command = "npm test", WorkingDirectory = "C:/fixture", Stdout = "fixture output", Stderr = "fixture warning", OutputTruncated = true, ExitCode = 2, Seconds = 2.3 };
        var details = RuntimeActivityView.BuildDetails(Assert.Single(ActivityProjection.Build([item])), item);
        var host = new Window { Width = 600, Height = 800, Content = details }; host.Show(); host.UpdateLayout();
        try
        {
            var text = string.Join('\n', details.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).Concat(details.GetVisualDescendants().OfType<SelectableTextBlock>().Select(block => block.Text)));
            Assert.Contains("npm test", text); Assert.Contains("C:/fixture", text); Assert.Contains("stdout", text); Assert.Contains("stderr", text); Assert.Contains("truncated", text);
            Assert.DoesNotContain("stream not reported", text);
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public void Simple_operations_have_explicit_disclosure_and_protocol_payload_stays_folded()
    {
        WithWindow((main, workspace) =>
        {
            var session = new Session();
            var item = RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, Provider = "Antigravity", NativeType = "initialize", Title = "{\"jsonrpc\":\"2.0\",\"result\":{}}", Detail = "{\"serverInfo\":\"fixture\"}" });
            RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.SkillUsed, Title = "Skill supplied: caveman", Detail = "Response style supplied" });
            workspace.ShowSession(session);
            var view = new RuntimeActivityView(main); main.Content = view; main.UpdateLayout();
            var disclosures = view.GetVisualDescendants().OfType<Button>().Where(button => (AutomationProperties.GetName(button) ?? "").StartsWith("Inspect ")).ToArray();
            Assert.Equal(2, disclosures.Length);
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), text => (text.Text ?? "").Contains("jsonrpc"));
            disclosures[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); main.UpdateLayout();
            Assert.Contains(view.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Close selected evidence");
            var technical = view.GetVisualDescendants().OfType<Expander>().Single(expander => Equals(expander.Header, "Technical diagnostics"));
            Assert.False(technical.IsExpanded);
            view.SetTab("Files"); main.UpdateLayout();
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Close selected evidence");
        });
    }

    [AvaloniaFact]
    public void Failed_request_with_possible_writes_still_offers_retry_and_another_agent()
    {
        WithWindow((main, workspace) =>
        {
            workspace.ShowSession(new Session { Mode = "build", Status = SessionStatus.StartFailed, Request = "Preserved original request", Outcome = new() { Headline = "Antigravity could not start", Reason = "Initialization stopped", PrimaryFailure = "{\"jsonrpc\":\"2.0\"}" }, RecoveryCheckpoints = [new() { WriteInspectionRequired = true, FileObservations = ["src/game.js: state unknown"] }] });
            main.UpdateLayout();
            var buttons = main.GetVisualDescendants().OfType<Button>().Select(AutomationProperties.GetName).ToArray();
            // A possible write is information, not a lock: Retry, Try another agent and Show changed files stay available.
            Assert.Contains("Retry", buttons); Assert.Contains("Try another agent", buttons); Assert.Contains("Show changed files", buttons);
            Assert.Contains(main.GetVisualDescendants().OfType<TextBlock>(), block => (block.Text ?? "").Contains("Files may have changed"));
        });
    }

    [AvaloniaFact]
    public void Persistence_failure_is_separate_from_provider_incident_and_keeps_completed_work()
    {
        WithWindow((main, workspace) =>
        {
            var session = new Session { Mode = "build", Status = SessionStatus.Partial, Request = "Preserved original request", PersistenceWarning = "The disk is full.", Outcome = new() { Headline = "Antigravity could not start", Reason = "Initialization stopped" } };
            session.Runs.Add(new() { Agent = "Completed maker", Outcome = "Ok", Purpose = "Completed work" });
            session.Runs.Add(new() { Agent = "Antigravity", Outcome = "Failed", Purpose = "Review" });
            workspace.ShowSession(session); main.UpdateLayout();
            var labels = main.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains("Session history could not be saved", labels); Assert.Contains("Antigravity could not start", labels);
            // Per-agent work lives in Home's folded technical details; completed work must be there once the user opens it.
            Assert.Single(main.GetVisualDescendants().OfType<Expander>(), item => item.Tag as string == session.Id && item.Header is "Technical details" or "Errors and technical details").IsExpanded = true;
            main.UpdateLayout();
            labels = main.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(labels, label => label.Contains("Completed maker"));
            Assert.Contains(main.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Retry saving session");
        });
    }

    [AvaloniaFact]
    public void Recorded_browser_operation_offers_separate_preview_without_loading_it()
    {
        WithWindow((main, workspace) =>
        {
            var session = new Session();
            var browser = RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.ToolCompleted, Title = "Browser navigation reported", Url = "https://example.com/observed", Provider = "Fixture browser", Detail = "Navigation reported by provider", Source = RuntimeEventSource.Synthetic });
            var prose = RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.ToolCompleted, Title = "echo https://example.com/not-observed", Source = RuntimeEventSource.Synthetic });
            workspace.ShowSession(session); main.ShowSurface(WorkspaceSurface.Activity); workspace.SelectRuntimeEvent(browser.Id); main.UpdateLayout();
            var inspect = main.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Inspect recorded page");
            inspect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); main.UpdateLayout();
            Assert.Contains(main.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Open preview example.com:443/observed");
            Assert.Empty(main.GetVisualDescendants().OfType<WebPreview>());
            main.ShowSurface(WorkspaceSurface.Activity); workspace.SelectRuntimeEvent(prose.Id); main.UpdateLayout();
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Inspect recorded page");
        });
    }

    [AvaloniaFact]
    public void Grouped_provider_incident_keeps_recorded_stage_and_diagnostics_folded()
    {
        var first = new RuntimeEvent { Kind = RuntimeEventKind.Error, NativeId = "incident", RunId = "run", Title = "Provider stopped", FailureStage = "Initialize", Diagnostics = "{\"jsonrpc\":\"2.0\",\"retained\":true}" };
        var next = first with { Id = Guid.NewGuid().ToString("N"), Title = "Recovery requires inspection", FailureStage = "", Diagnostics = "", Detail = "Possible writes require review." };
        var details = RuntimeActivityView.BuildDetails(Assert.Single(ActivityProjection.Build([first, next])), next);
        var host = new Window { Width = 500, Height = 700, Content = details }; host.Show(); host.UpdateLayout();
        try
        {
            var diagnostics = details.GetVisualDescendants().OfType<Expander>().First(expander => Equals(expander.Header, "Technical diagnostics") && expander.Content is SelectableTextBlock text && (text.Text ?? "").Contains("retained"));
            Assert.False(diagnostics.IsExpanded);
            var text = Assert.IsType<SelectableTextBlock>(diagnostics.Content).Text;
            Assert.Contains("Stage: Initialize", text); Assert.Contains("retained", text);
        }
        finally { host.Close(); }
    }

    private static void WithWindow(Action<MainWindow, Workspace> action)
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-failure-activity-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace) { Width = 1100, Height = 850 };
        try { main.Show(); main.Navigate("home"); main.UpdateLayout(); action(main, workspace); }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
