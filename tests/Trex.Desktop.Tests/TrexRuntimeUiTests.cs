using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexRuntimeUiTests
{
    [Fact]
    public void Conversation_graph_state_round_trips_and_isolates_roots_and_project_scopes()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-conversation-graph-state-" + Guid.NewGuid().ToString("N"));
        Workspace? workspace = null; Workspace? restoredWorkspace = null;
        try
        {
            var core = new TrexCore(PlatformFactory.Create(root));
            core.Settings.FirstRunComplete = true;
            workspace = new Workspace(core, null);
            var first = new Session { Id = "graph-root-one", Projectless = true, Status = SessionStatus.Unverified };
            var next = new Session { Id = "graph-turn-two", Projectless = true, ContinuedFrom = first.Id, Status = SessionStatus.Unverified };
            core.Sessions.Save(first); core.Sessions.Save(next);
            workspace.ShowSession(next);
            Assert.Equal(new[] { first.Id, next.Id }, workspace.ConversationGraphTurns(next).Select(turn => turn.Id));
            var firstState = workspace.ConversationGraphState(next);
            firstState.Zoom = .63; firstState.OffsetX = 73; firstState.Selected = "turn-two-event"; firstState.DetailNode = "agent-key";
            firstState.NodePositions["agent-key"] = new() { X = 640, Y = 220, Width = 112, Height = 112 };
            workspace.SaveState();

            var separate = new Session { Id = "graph-root-separate", Projectless = true, Status = SessionStatus.Unverified };
            core.Sessions.Save(separate); workspace.ShowSession(separate);
            var separateState = workspace.ConversationGraphState(separate);
            Assert.NotSame(firstState, separateState);
            Assert.Equal(1, separateState.Zoom);
            separateState.Zoom = .91; workspace.SaveState();

            var projectA = Path.Combine(root, "project-a"); var projectB = Path.Combine(root, "project-b");
            var sameIdInA = new Session { Id = "shared-project-session-id", Project = projectA, Status = SessionStatus.Unverified };
            var sameIdInB = new Session { Id = "shared-project-session-id", Project = projectB, Status = SessionStatus.Unverified };
            var projectAState = workspace.ConversationGraphState(sameIdInA); projectAState.Zoom = .48;
            var projectBState = workspace.ConversationGraphState(sameIdInB);
            Assert.NotSame(projectAState, projectBState); Assert.Equal(1, projectBState.Zoom);
            var projectParent = new Session { Id = "graph-project-parent", Project = projectA, Status = SessionStatus.Unverified };
            var wrongScopeChild = new Session { Id = "graph-wrong-scope-child", Project = projectB, ContinuedFrom = projectParent.Id, Status = SessionStatus.Unverified };
            var clone = new Session { Id = "graph-clone", Projectless = true, ClonedFrom = first.Id, ContinuedFrom = first.Id, Status = SessionStatus.Unverified };
            core.Sessions.Save(projectParent); core.Sessions.Save(wrongScopeChild); core.Sessions.Save(clone);
            workspace.ShowSession(wrongScopeChild);
            Assert.Equal(new[] { wrongScopeChild.Id }, workspace.ConversationGraphTurns(wrongScopeChild).Select(turn => turn.Id));
            Assert.Equal(new[] { clone.Id }, workspace.ConversationGraphTurns(clone).Select(turn => turn.Id));

            workspace.Shutdown(); workspace = null;
            var restoredCore = new TrexCore(PlatformFactory.Create(root));
            restoredWorkspace = new Workspace(restoredCore, null); restoredWorkspace.ShowSession(next);
            var restored = restoredWorkspace.ConversationGraphState(next);
            Assert.Equal(.63, restored.Zoom, 2); Assert.Equal(73, restored.OffsetX);
            Assert.Equal("turn-two-event", restored.Selected); Assert.Equal("agent-key", restored.DetailNode);
            var restoredPosition = restored.NodePositions["agent-key"];
            Assert.Equal((640, 220, 112, 112), (restoredPosition.X, restoredPosition.Y, restoredPosition.Width, restoredPosition.Height));
            var restoredSeparate = restoredWorkspace.ConversationGraphState(separate);
            Assert.Equal(.91, restoredSeparate.Zoom, 2);
        }
        finally
        {
            restoredWorkspace?.Shutdown(); workspace?.Shutdown();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Summary_does_not_call_mixed_provider_evidence_a_demo_only_run(bool mixed)
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-mixed-source-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        var session = new Session { Title = "Provenance regression fixture", Status = SessionStatus.Unverified };
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.RequestStarted, Source = RuntimeEventSource.Synthetic, Title = "Demo fixture goal" });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Source = mixed ? RuntimeEventSource.Provider : RuntimeEventSource.Synthetic, Title = "Recorded fixture run" });
        workspace.ShowSession(session);
        var view = new RuntimeActivityView(main);
        var host = new Window { Width = 420, Height = 700, Content = view }; host.Show(); host.UpdateLayout();
        try
        {
            var labels = view.GetVisualDescendants().OfType<TextBlock>().Select(item => item.Text ?? "").ToArray();
            if (mixed)
            {
                Assert.Contains(labels, text => text.Contains("Contains demo evidence", StringComparison.Ordinal));
                Assert.DoesNotContain(labels, text => text.Contains("no AI ran", StringComparison.Ordinal));
            }
            else Assert.Contains(labels, text => text.Contains("Demo; no AI ran", StringComparison.Ordinal));
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Group_member_selection_synchronizes_surfaces_and_filter_does_not_show_stale_details()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-group-ui-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        var session = new Session { Title = "Synthetic grouped review", Status = SessionStatus.Unverified };
        var first = RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.FileRead, RunId = "r", Path = "src/one.cs", Title = "First source", Detail = "First detail" });
        var second = RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.FileRead, RunId = "r", Path = "src/مشروع/two.cs", Title = "Second source", Detail = "Second detail" });
        workspace.ShowSession(session);
        var activity = new RuntimeActivityView(main, compact: true);
        activity.SetDisclosure(ActivityDisclosure.Detailed);
        var graph = new RuntimeActivityView(main, initialTab: "Graph", showNavigation: false);
        var host = new Window { Width = 1000, Height = 900, Content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Children = { activity, graph } } };
        Grid.SetColumn(graph, 1); host.Show(); host.UpdateLayout();
        try
        {
            workspace.SelectRuntimeEvent(second.Id); host.UpdateLayout();
            Assert.Contains(activity.GetVisualDescendants().OfType<ListBox>(), list => list.SelectedItem is ActivityGroup group && group.Events.Any(item => item.Id == second.Id));
            Assert.Contains(second.Id, Assert.Single(graph.GetVisualDescendants().OfType<NexusGraphView>()).SelectedEntity!.EvidenceIds!);
            var evidence = activity.GetVisualDescendants().OfType<ListBox>().Single(list => list.SelectedItem is RuntimeEvent);
            evidence.SelectedItem = first; host.UpdateLayout();
            Assert.Equal(first.Id, workspace.SelectedRuntimeEventId);
            Assert.Contains(first.Id, Assert.Single(graph.GetVisualDescendants().OfType<NexusGraphView>()).SelectedEntity!.EvidenceIds!);
            activity.GetVisualDescendants().OfType<TextBox>().Single(text => Avalonia.Automation.AutomationProperties.GetName(text) == "Filter runtime activity").Text = "not-found";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Assert.DoesNotContain(activity.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.Text == "First detail");
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Compact_graph_tab_is_spatial_and_view_state_survives_expansion_and_restart()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-graph-state-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        Workspace? restoredWorkspace = null; MainWindow? restoredMain = null; Window? restoredHost = null;
        var session = new Session { Id = "graph-state-fixture", Projectless = true, Status = SessionStatus.Unverified,
            Tasks = [new() { Id = "task", Title = "Observed task", Agent = "Graph agent" }] };
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Source = RuntimeEventSource.Synthetic,
            Agent = "Graph agent", RunId = "run", TaskId = "task", Title = "Observed task" });
        workspace.ShowSession(session);
        var view = new RuntimeActivityView(main, compact: true, initialTab: "Graph", showNavigation: false);
        var host = new Window { Width = 500, Height = 720, Content = view };
        host.Show(); host.UpdateLayout();
        try
        {
            var nexus = Assert.Single(view.GetVisualDescendants().OfType<NexusGraphView>());
            var canvas = Assert.Single(view.GetVisualDescendants().OfType<NexusCanvas>());
            Assert.Contains(nexus.Snapshot.Entities, n => n.Kind == NexusKind.Agent);
            Assert.Contains(nexus.Snapshot.Entities, n => n.Kind == NexusKind.Task);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            canvas.Scale(.72 / canvas.Zoom);
            var expectedPan = canvas.Pan;
            var expand = view.GetVisualDescendants().OfType<Button>().Single(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Expand");
            expand.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var expanded = Assert.Single(host.OwnedWindows); expanded.UpdateLayout(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(.72, Assert.Single(expanded.GetVisualDescendants().OfType<NexusCanvas>()).Zoom, 2);
            expanded.Close(); workspace.SaveState();
            var restoredCore = new TrexCore(PlatformFactory.Create(root));
            restoredWorkspace = new Workspace(restoredCore, null); restoredWorkspace.ShowSession(session);
            restoredMain = new MainWindow(restoredWorkspace);
            var restoredView = new RuntimeActivityView(restoredMain, compact: true, initialTab: "Graph", showNavigation: false);
            restoredHost = new Window { Width = 500, Height = 720, Content = restoredView };
            restoredHost.Show(); restoredHost.UpdateLayout(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var restoredCanvas = Assert.Single(restoredView.GetVisualDescendants().OfType<NexusCanvas>());
            Assert.Equal(.72, restoredCanvas.Zoom, 2); Assert.Equal(expectedPan, restoredCanvas.Pan);
        }
        finally
        {
            RuntimeGraph.CloseWorkspace(view.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control is NexusGraphView));
            restoredHost?.Close(); restoredMain?.Close(); restoredWorkspace?.Shutdown();
            host.Close(); main.Close(); workspace.Shutdown();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task Inline_approval_is_scoped_and_denial_resolves_without_trust_changes()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-approve-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        try
        {
            var pending = workspace.RequestApprovalAsync(new("Run migration", "Changes schema", ["Fixture"]), default);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var item = Assert.Single(workspace.PendingApprovals);
            workspace.ResolveApproval(item.Id, false);
            Assert.Equal(Trex.Core.Orchestration.ApprovalDecision.Deny, await pending);
            Assert.Empty(workspace.PendingApprovals);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Runtime_surface_replays_provenance_and_selects_shared_event_at_compact_width()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-ui-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        var session = new Session { Project = "fixture", Title = "Synthetic review", Status = SessionStatus.Unverified };
        var item = RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.CommandCompleted, Source = RuntimeEventSource.Synthetic, Title = "التحقق من الملفات / command with long English path", Detail = "Fixture only; no tests ran", ExitCode = 0 });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.UsageUpdated, Source = RuntimeEventSource.Synthetic, Usage = new() { InputTokens = 12, OutputTokens = 3 } });
        workspace.ShowSession(session);
        var view = new RuntimeActivityView(main);
        var host = new Window { Width = 720, Height = 800, Content = view }; host.Show(); host.UpdateLayout();
        try
        {
            Assert.NotEmpty(view.GetVisualDescendants().OfType<ListBox>());
            view.SetDisclosure(ActivityDisclosure.Detailed); workspace.SelectRuntimeEvent(item.Id); host.UpdateLayout();
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), text => (text.Text ?? "").Contains("Synthetic / demo"));
            view.SetTab("Graph");
            view.SetDisclosure(ActivityDisclosure.Detailed);
            view.GetVisualDescendants().OfType<TextBox>().Single(text => Avalonia.Automation.AutomationProperties.GetName(text) == "Filter runtime activity").Text = "definitely-no-matching-runtime-event";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            Assert.Single(view.GetVisualDescendants().OfType<NexusGraphView>());
            session.DroppedEvents = 1;
            view.SetTab("Usage"); host.UpdateLayout();
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), text => (text.Text ?? "").StartsWith("Partial"));
            workspace.ClearSession(); host.UpdateLayout();
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), text => (text.Text ?? "").Contains("Fixture only; no tests ran"));
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }
}




