using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexActivityRetentionTests
{
    [AvaloniaFact]
    public void Live_group_keeps_selection_expansion_and_reader_position_while_output_appends()
    {
        using var fixture = new Fixture();
        var started = RuntimeEvents.Append(fixture.Session, Event(RuntimeEventKind.CommandStarted, "Run local fixture"));
        var first = RuntimeEvents.Append(fixture.Session, Event(RuntimeEventKind.CommandOutput, "First output") with { Detail = "First visible detail" });
        fixture.Workspace.ShowSession(fixture.Session);
        fixture.View.SetDisclosure(ActivityDisclosure.Detailed); fixture.View.Refresh(); fixture.Host.Show(); Pump(fixture.Host);
        fixture.Workspace.SelectRuntimeEvent(started.Id); Pump(fixture.Host);
        var evidence = fixture.View.GetVisualDescendants().OfType<ListBox>().Single(list => list.SelectedItem is RuntimeEvent);
        var metadata = fixture.View.GetVisualDescendants().OfType<Trex.Desktop.Ui.TextDisclosure>().Single(item => item.Header as string == "Source metadata"); metadata.IsExpanded = true;
        var row = fixture.View.GetVisualDescendants().OfType<Trex.Desktop.Ui.TextDisclosure>().Single(item => item.Tag as string == first.Id); row.IsExpanded = true;
        for (var index = 0; index < 100; index++) RuntimeEvents.Append(fixture.Session, Event(RuntimeEventKind.CommandOutput, "Output " + index) with { Detail = "Observed fixture output " + index });
        fixture.View.Refresh(); Pump(fixture.Host);
        Assert.Same(evidence, fixture.View.GetVisualDescendants().OfType<ListBox>().Single(list => list.SelectedItem is RuntimeEvent));
        Assert.Equal(started.Id, fixture.Workspace.SelectedRuntimeEventId);
        Assert.Same(metadata, fixture.View.GetVisualDescendants().OfType<Trex.Desktop.Ui.TextDisclosure>().Single(item => item.Header as string == "Source metadata")); Assert.True(metadata.IsExpanded);
        var scroll = evidence.GetVisualDescendants().OfType<ScrollViewer>().Single();
        Assert.InRange(scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y, -1, 48);
        // The reader wheels to the top, which is the only thing that makes the place theirs: assigning the offset is not a scroll
        // anybody can make, and a state no reader can produce is not worth asserting.
        var over = scroll.TranslatePoint(new Point(scroll.Bounds.Width / 2, scroll.Bounds.Height / 2), fixture.Host);
        Assert.NotNull(over);
        fixture.Host.MouseMove(over!.Value);
        for (var notch = 0; notch < 200 && scroll.Offset.Y > 0; notch++) { fixture.Host.MouseWheel(over.Value, new Vector(0, 1)); Pump(fixture.Host); }
        Pump(fixture.Host);
        var reading = scroll.Offset;
        Assert.Equal(0, reading.Y);
        RuntimeEvents.Append(fixture.Session, Event(RuntimeEventKind.CommandOutput, "More output") with { Detail = "New observation" });
        fixture.View.Refresh(); Pump(fixture.Host);
        Assert.Equal(reading, scroll.Offset);
        Assert.Contains(fixture.View.GetVisualDescendants().OfType<FollowScrollView>(), follow => follow.Scroll == scroll && !follow.IsFollowing && follow.JumpToLatestButton.IsVisible);
        // The row the reader expanded keeps its expansion across the append. The list virtualises, so the row is only in the tree
        // while it is inside the realised range; the control the test expanded is the row itself, and a row that is realised has
        // to be expanded too.
        Assert.True(row.IsExpanded);
        Assert.DoesNotContain(fixture.View.GetVisualDescendants().OfType<Trex.Desktop.Ui.TextDisclosure>(), item => item.Tag as string == first.Id && !item.IsExpanded);
    }

    [AvaloniaFact]
    public void The_graph_fills_its_panel_from_edge_to_edge()
    {
        using var fixture = new Fixture();
        RuntimeEvents.Append(fixture.Session, Event(RuntimeEventKind.CommandStarted, "Task one"));
        fixture.Workspace.ShowSession(fixture.Session);
        // As the side panel makes it (WorkspacePanel): the panel has its own tabs, so the view shows none.
        var view = new RuntimeActivityView(fixture.Main, showNavigation: false);
        fixture.Host.Content = view; view.SetTab("Graph"); fixture.Host.Show(); Pump(fixture.Host);
        var graph = view.GetVisualDescendants().OfType<NexusGraphView>().Single();
        Assert.Equal(default, graph.TranslatePoint(default, view)!.Value);
        Assert.Equal(view.Bounds.Width, graph.Bounds.Width);
        view.SetTab("Activity"); Pump(fixture.Host);
        Assert.DoesNotContain(view.GetVisualDescendants(), item => item is NexusGraphView);
    }

    [AvaloniaFact]
    public void Graph_zoom_and_node_identity_survive_utility_switch_but_not_session_switch()
    {
        using var fixture = new Fixture();
        RuntimeEvents.Append(fixture.Session, Event(RuntimeEventKind.CommandStarted, "Task one"));
        fixture.Workspace.ShowSession(fixture.Session); fixture.View.SetTab("Graph"); fixture.Host.Show(); Pump(fixture.Host);
        // The graph is the Nexus atlas now: an "Expand" button opens it in its own window, with a canvas for zoom and entities for identity.
        var inline = fixture.View.GetVisualDescendants().OfType<NexusGraphView>().Single();
        var expand = fixture.View.GetVisualDescendants().OfType<Button>().Single(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Expand");
        expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(fixture.Host);
        var expanded = fixture.Host.OwnedWindows.Single();
        try
        {
            var nexus = Assert.IsType<NexusGraphView>(expanded.Content);
            var canvas = expanded.GetVisualDescendants().OfType<NexusCanvas>().Single();
            canvas.Scale(.7); var zoom = canvas.Zoom;
            var node = nexus.Snapshot.Entities.First(entity => entity.EventId.Length > 0);
            Assert.True(nexus.Select(node.Id));
            fixture.View.SetTab("Usage"); fixture.View.SetTab("Graph"); Pump(fixture.Host);
            Assert.Same(canvas, expanded.GetVisualDescendants().OfType<NexusCanvas>().Single()); Assert.Equal(zoom, canvas.Zoom);
            Assert.Equal(node.Id, nexus.SelectedEntity?.Id);
            RuntimeEvents.Append(fixture.Session, Event(RuntimeEventKind.TestStarted, "New test phase"));
            fixture.View.Refresh(); Pump(expanded);
            // The selected entity keeps its identity when another observed operation arrives.
            Assert.Equal(node.Id, nexus.SelectedEntity?.Id);
            Assert.Equal(zoom, canvas.Zoom);
            Assert.Contains(nexus.Snapshot.Entities, entity => entity.EvidenceText.Contains("TestStarted"));
            var next = new Session { Title = "Separate task", Status = SessionStatus.Unverified };
            RuntimeEvents.Append(next, Event(RuntimeEventKind.CommandStarted, "Task two"));
            fixture.Workspace.ShowSession(next); Pump(fixture.Host);
            Assert.False(expanded.IsVisible);
            Assert.DoesNotContain(fixture.View.GetVisualDescendants().OfType<NexusGraphView>(), view => ReferenceEquals(view, inline));
        }
        finally { expanded.Close(); }
    }

    [AvaloniaFact]
    public void Activity_remains_chronological_and_current_action_marks_newest_retained_group()
    {
        using var fixture = new Fixture();
        var first = RuntimeEvents.Append(fixture.Session, Event(RuntimeEventKind.PlanCreated, "Plan source review"));
        var last = RuntimeEvents.Append(fixture.Session, Event(RuntimeEventKind.ToolStarted, "Inspect latest file"));
        fixture.Workspace.ShowSession(fixture.Session); fixture.Host.Show(); Pump(fixture.Host);
        var list = fixture.View.GetVisualDescendants().OfType<ListBox>().Single();
        var groups = ((IEnumerable<ActivityGroup>)list.ItemsSource!).ToArray();
        Assert.Equal(new[] { first.Id, last.Id }, groups.Select(group => group.Id));
        Assert.Contains(fixture.View.GetVisualDescendants().OfType<TextBlock>(), item => item.Text == "Current action");
    }

    private static RuntimeEvent Event(RuntimeEventKind kind, string title) => new()
    { Kind = kind, Title = title, Agent = "Fixture engineer", RunId = "fixture-run", NativeId = "fixture-command", Source = RuntimeEventSource.Synthetic };
    private static IEnumerable<string> Chain(object? start) { for (var node = start as Visual; node is not null; node = node.GetVisualParent()) yield return node.GetType().Name + "[" + node.Bounds + "]"; }

    private static void Pump(Window host) { host.UpdateLayout(); Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    private sealed class Fixture : IDisposable
    {
        public Workspace Workspace { get; }
        public MainWindow Main { get; }
        public RuntimeActivityView View { get; }
        public Window Host { get; }
        public Session Session { get; } = new() { Title = "Synthetic streamed evidence", Status = SessionStatus.Unverified };
        public Fixture()
        {
            var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-retained-activity-" + Guid.NewGuid().ToString("N"))));
            core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
            Workspace = new Workspace(core, null); Main = new MainWindow(Workspace);
            View = new RuntimeActivityView(Main, compact: true); Host = new Window { Width = 720, Height = 900, Content = View };
        }
        public void Dispose() { Host.Close(); Main.Close(); Workspace.Shutdown(); }
    }
}

