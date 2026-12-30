using Avalonia.Controls.Primitives;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Artifacts;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexHomeRedesignTests
{
    private static (TrexCore Core, Workspace Workspace, MainWindow Main) Open(params string[] agents)
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-redesign-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        core.Settings.EnabledAgents = [.. agents];
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        main.Navigate("home"); main.Show(); main.UpdateLayout();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return (core, workspace, main);
    }

    [Fact]
    public void Status_dot_maps_states_to_consistent_colors_and_never_calls_an_unproven_agent_verified()
    {
        var none = (false, false);
        Assert.Equal(("WarningBrush", AgentDotState.Unverified), Pick(AgentStatusDot.Map(AgentReadiness.InstalledReady, null, false, false, "", none)));
        Assert.Contains("Not verified yet", AgentStatusDot.Map(AgentReadiness.InstalledReady, null, false, false, "", none).Tooltip);
        Assert.Equal(("SuccessBrush", AgentDotState.Ready), Pick(AgentStatusDot.Map(AgentReadiness.InstalledReady, null, false, false, "", (true, false))));
        Assert.Equal(("SuccessBrush", AgentDotState.Ready), Pick(AgentStatusDot.Map(AgentReadiness.InstalledReady, null, false, false, "", (false, true))));
        Assert.Equal(("InfoBrush", AgentDotState.Working), Pick(AgentStatusDot.Map(AgentReadiness.InstalledReady, AgentWorkState.Planning, true, false, "", none)));
        Assert.Equal(("AccentBrush", AgentDotState.NeedsYou), Pick(AgentStatusDot.Map(AgentReadiness.InstalledReady, AgentWorkState.Working, true, true, "", none)));
        Assert.Equal(("DangerBrush", AgentDotState.Failed), Pick(AgentStatusDot.Map(AgentReadiness.InstalledReady, AgentWorkState.Failed, false, false, "", (true, true), "timeout")));
        Assert.Equal(("DangerBrush", AgentDotState.Failed), Pick(AgentStatusDot.Map(AgentReadiness.InstalledReady, null, false, false, "model gone", (true, true))));
        Assert.Equal(("DangerBrush", AgentDotState.Failed), Pick(AgentStatusDot.Map(AgentReadiness.InstalledAuthRequired, null, false, false, "", none)));
        Assert.Equal(("DangerBrush", AgentDotState.Unavailable), Pick(AgentStatusDot.Map(AgentReadiness.NotInstalled, null, false, false, "", none)));
        Assert.Equal(("Text3Brush", AgentDotState.Checking), Pick(AgentStatusDot.Map(AgentReadiness.Checking, null, false, false, "", none)));
        Assert.Equal(("WarningBrush", AgentDotState.Unverified), Pick(AgentStatusDot.Map(AgentReadiness.InstalledUnverified, null, false, false, "", (true, true))));
        static (string, AgentDotState) Pick(AgentStatusDot.Look look) => (look.BrushKey, look.State);
    }

    [AvaloniaFact]
    public void Agent_cards_show_a_status_dot_not_status_text_and_a_refresh_models_button()
    {
        var (_, workspace, main) = Open("codex", "claude-code");
        try
        {
            if (workspace.Members().Count < 2) return; // Home lists only agents installed on this machine; CI runners have none.
            var texts = main.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToList();
            Assert.DoesNotContain(texts, text => text.Contains("execution unverified", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain("Connected", texts);
            // Each agent is a small circle with a status dot; its tooltip names the agent and its state, and its card opens beside it.
            var orbs = main.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("agent-orb")).ToList();
            Assert.Equal(2, orbs.Count);
            Assert.All(orbs, orb => Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(orb) as string)));
            Assert.All(orbs, orb => Assert.Single(orb.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>(), dot => dot.Name == "StatusDot"));
            Assert.All(orbs, orb => Assert.Equal(PlacementMode.RightEdgeAlignedTop, ((Flyout)orb.Flyout!).Placement));
            var refresh = main.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Refresh models");
            Assert.Equal("Refresh models", ToolTip.GetTip(refresh));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Role_menu_keeps_leader_and_backup_exclusive()
    {
        var (core, workspace, main) = Open("codex", "claude-code");
        try
        {
            if (workspace.Members().Count < 2) return; // Home lists only agents installed on this machine; CI runners have none.
            RadioButton Choice(string agent, string title)
            {
                // The role control lives in the agent's card, which opens beside the agent's circle.
                var role = main.GetVisualDescendants().OfType<Button>().Where(orb => orb.Classes.Contains("agent-orb"))
                    .SelectMany(orb => ((Control)((Flyout)orb.Flyout!).Content!).GetLogicalDescendants().OfType<Button>()).Single(button => button.Name == "RoleButton"
                    && (AutomationProperties.GetName(button) ?? "").StartsWith("Role for " + agent + ":", StringComparison.Ordinal));
                var panel = (Control)((Flyout)role.Flyout!).Content!;
                return panel.GetLogicalDescendants().OfType<RadioButton>().Single(radio => AutomationProperties.GetName(radio) == title);
            }
            void Refresh() { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); main.UpdateLayout(); }

            Choice("Codex", "Primary Leader").IsChecked = true; Refresh();
            Assert.Equal("codex", core.Settings.Leader);
            Assert.Equal("", core.Settings.BackupAgent);

            Choice("Claude Code", "Backup Leader").IsChecked = true; Refresh();
            Assert.Equal("claude-code", core.Settings.BackupAgent);
            Assert.Equal("codex", core.Settings.Leader);
            Assert.Equal(AgentRole.BackupLeader, OrchestrationRoles.RoleOf(core.Settings, "claude-code"));

            // The Backup Worker is an independent role: a second agent can hold it without touching the Backup Leader.
            Choice("Claude Code", "Backup Worker").IsChecked = true; Refresh();
            Assert.Equal("claude-code", core.Settings.BackupWorker);
            Assert.Equal("", core.Settings.BackupAgent);

            // Making the backup the Leader removes its backup role instead of holding both.
            Choice("Claude Code", "Primary Leader").IsChecked = true; Refresh();
            Assert.Equal("claude-code", core.Settings.Leader);
            Assert.Equal("", core.Settings.BackupWorker);
            Assert.Equal(AgentRole.Member, OrchestrationRoles.RoleOf(core.Settings, "codex"));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Disclosure_arrow_points_right_when_closed_and_down_when_open_without_row_buttons()
    {
        var body = new TextBlock { Text = "details" };
        var section = Disclosure.Create("Execution details", body);
        var window = new Window { Content = section }; window.Show();
        try
        {
            var arrow = section.GetLogicalDescendants().OfType<Button>().Single();
            Assert.Equal(Disclosure.ArrowName, arrow.Name);
            Assert.Contains("disclosure", arrow.Classes);
            Assert.Equal("closed", arrow.Tag);
            Assert.False(body.IsEffectivelyVisible);
            Assert.Equal(Avalonia.Layout.HorizontalAlignment.Right, arrow.HorizontalAlignment);
            arrow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("open", arrow.Tag);
            Assert.True(Disclosure.IsOpen(section));
            Assert.Equal("Hide Execution details", AutomationProperties.GetName(arrow));
            arrow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("closed", arrow.Tag);
            Assert.False(Disclosure.IsOpen(section));
        }
        finally { window.Close(); }
    }

    [Fact]
    public void Execution_and_change_rows_carry_table_data()
    {
        var session = new Session { Mode = "build" };
        session.Tasks.Add(new TaskItem { Id = "a", Title = "Build form", Agent = "codex", State = TaskState.Done, Result = "Added", AffectedFiles = ["a.cs", "b.cs"],
            Started = DateTimeOffset.UtcNow.AddSeconds(-75), Ended = DateTimeOffset.UtcNow });
        session.Tasks.Add(new TaskItem { Id = "b", Title = "Review", Agent = "", State = TaskState.Failed, Error = "Timed out" });
        var rows = HomePage.ExecutionRows(session, id => id == "codex" ? "Codex" : id);
        Assert.Equal(["a", "b"], rows.Select(row => row.Number));
        Assert.Equal("Codex", rows[0].Agent);
        Assert.Equal(2, rows[0].Files);
        Assert.Equal("1m 15s", rows[0].Duration);
        Assert.Contains("Result: Added", rows[0].Details);
        Assert.Equal("–", rows[1].Agent);
        Assert.Contains("Error: Timed out", rows[1].Details);

        Assert.Empty(HomePage.ChangeRows(session));
        session.Changes.Add(new FileChange { Path = "a.cs", Kind = "added", Added = 10, Removed = 0 });
        session.Changes.Add(new FileChange { Path = "b.png", Kind = "modified" });
        session.Changes.Add(new FileChange { Path = "new.cs", OldPath = "old.cs", Kind = "renamed", Added = 1, Removed = 1 });
        var changes = HomePage.ChangeRows(session);
        Assert.Equal(["a.cs", "b.png", "old.cs -> new.cs"], changes.Select(row => row.Path));
        Assert.Equal(["Added", "Modified", "Renamed"], changes.Select(row => row.Status));
        Assert.Equal("+10 -0", changes[0].Lines);
        Assert.Equal("", changes[1].Lines);
        Assert.Equal("old.cs -> new.cs", changes[2].Path);
    }

    [AvaloniaFact]
    public void Home_result_shows_execution_table_and_changes_empty_state()
    {
        var (_, workspace, main) = Open("codex");
        try
        {
            var session = new Session { Title = "Check", Request = "Check the build", Status = SessionStatus.Failed, Mode = "build",
                Outcome = new Outcome { Headline = "Build check failed", Reason = "Tests failed." } };
            session.Tasks.Add(new TaskItem { Id = "task-1", Title = "Run tests", Agent = "codex", State = TaskState.Failed, Error = "2 failures" });
            workspace.ShowSession(session); main.UpdateLayout(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            // The table is there when the person opens the details; a problem does not open a wall of small text by itself.
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<StackPanel>(), panel => panel.Name == "ExecutionTable");
            main.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Details of this answer, hidden").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            main.UpdateLayout(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Single(main.GetVisualDescendants().OfType<StackPanel>(), panel => panel.Name == "ExecutionTable");
            // A request that stopped before any change says what happened, not that no file changed.
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<TextBlock>(), block => block.Name == "ChangesEmpty");
            var arrow = main.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Show details for Run tests");
            arrow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("open", arrow.Tag);
            var done = new Session { Title = "Done", Request = "Check the build", Status = SessionStatus.Complete, Mode = "build", Outcome = new Outcome { Headline = "Done", Reason = "It builds." } };
            workspace.ShowSession(done); main.UpdateLayout(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal("No file changes in this chat.", main.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "ChangesEmpty").Text);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [Fact]
    public void Usage_ring_text_distinguishes_quota_tokens_local_and_unknown()
    {
        var quota = AgentUsageSummary.Build("codex", new AccountUsage { Reported = true, Origin = UsageOrigin.ProviderQuota, Windows = [new("5-hour", 42, null)] }, []);
        Assert.Equal("42", HomePage.RingText(quota));
        var tokens = AgentUsageSummary.Build("opencode", new AccountUsage { Origin = UsageOrigin.ProviderTokens, TokenWindows = [new("Last 7 days", 1_250_000, TimeSpan.FromDays(7))] }, []);
        Assert.Equal(UsageEvidence.ProviderTokens, tokens.Evidence);
        Assert.Null(tokens.UsedFraction); // no budget: never a fake percentage
        Assert.Equal("1.3M", HomePage.RingText(tokens));
        Assert.DoesNotContain("budget", tokens.Tooltip("OpenCode"), StringComparison.OrdinalIgnoreCase); // the weekly token budget feature is gone
        var local = AgentUsageSummary.Build("ollama", new AccountUsage { Origin = UsageOrigin.LocalRuntime, Plan = "Local" }, []);
        Assert.Equal("L", HomePage.RingText(local));
        var unknown = AgentUsageSummary.Build("antigravity", AccountUsage.NotReported("No usage command."), []);
        Assert.Equal("–", HomePage.RingText(unknown));
        Assert.Contains("No usage command.", unknown.Tooltip("Antigravity"));
        var transcripts = AgentUsageSummary.Build("claude-code", new AccountUsage { Origin = UsageOrigin.LocalTranscripts, TokenWindows = [new("Last 7 days", 10, TimeSpan.FromDays(7))] }, []);
        Assert.Contains("counted locally", transcripts.Tooltip("Claude Code"));
    }

    [AvaloniaFact]
    public async Task Side_panel_runs_a_script_through_its_runtime_and_shows_captured_output()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (_, workspace, main) = Open("codex");
        var folder = Path.Combine(Path.GetTempPath(), "trex-run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var script = Path.Combine(folder, "hello.ps1");
            File.WriteAllText(script, "Write-Output ('sum=' + (20 + 22))\nWrite-Error 'warned'\n");
            var panel = main.WorkspacePanel;
            panel.RunArtifact(script);
            await panel.ArtifactRunCompletion;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.NotNull(panel.LastArtifactRun);
            Assert.Equal(ArtifactRunKind.Execute, panel.LastArtifactRun!.Plan.Kind);
            Assert.Contains("sum=42", panel.LastArtifactRun.Stdout);
            Assert.Contains("warned", panel.LastArtifactRun.Stderr);
        }
        finally { main.Close(); workspace.Shutdown(); try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Artifact_runner_reports_missing_tools_and_cancels_long_runs()
    {
        var home = Path.Combine(Path.GetTempPath(), "trex-runner-" + Guid.NewGuid().ToString("N"));
        var platform = PlatformFactory.Create(home);
        var runner = new ArtifactRunner(platform, new Trex.Core.Runtime.ProcessRunner(platform), null);
        Assert.Null(runner.Plan("notes.txt"));
        Assert.Equal(ArtifactRunKind.Render, runner.Plan("scene.blend")!.Kind);
        Assert.Equal(ArtifactRunKind.Convert, runner.Plan("part.STEP")!.Kind);
        Assert.Contains("--disable-autoexec", ArtifactRunner.Arguments(runner.Plan("scene.blend")!, "scene.blend", "out"));
        if (!OperatingSystem.IsWindows()) return;
        var folder = Path.Combine(home, "work"); Directory.CreateDirectory(folder);
        var slow = Path.Combine(folder, "slow.ps1");
        File.WriteAllText(slow, "Start-Sleep -Seconds 60\n");
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var started = DateTimeOffset.UtcNow;
        var result = await runner.RunAsync(slow, Path.Combine(home, "out"), cancel.Token);
        Assert.Equal(ArtifactRunStatus.Cancelled, result.Status);
        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Terminal_starts_without_a_project_and_reports_each_command_result()
    {
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), NativeTerminalPane.StartDirectory(null));
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), NativeTerminalPane.StartDirectory(Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid())));
        Assert.Equal(Path.GetTempPath(), NativeTerminalPane.StartDirectory(Path.GetTempPath()));
        Assert.Contains("done", NativeTerminalPane.PowerShellBootstrap);
        Assert.Contains("failed", NativeTerminalPane.PowerShellBootstrap);
        Assert.Contains("exit $code", NativeTerminalPane.PowerShellBootstrap);
    }
}
