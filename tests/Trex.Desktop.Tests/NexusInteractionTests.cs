using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

// Replaces the retired card, lane, slider and per-node-control assertions.
public sealed class NexusInteractionTests
{
    [Theory]
    [InlineData(.35, 100, 70)]
    [InlineData(1, -100, 100)]
    [InlineData(2, 0, -170)]
    public void Arrow_points_along_curve_tangent_at_each_zoom(double zoom, double x, double y)
    {
        var target = new Point(x * zoom, y * zoom);
        var curve = NexusCanvas.ConnectionGeometry(new Point(0, 0), target, Math.Max(6, 23 * zoom), Math.Max(6, 33 * zoom));
        Assert.True(curve.HasValue);
        var geometry = curve.Value;
        var baseX = (geometry.Wing1.X + geometry.Wing2.X) / 2;
        var baseY = (geometry.Wing1.Y + geometry.Wing2.Y) / 2;
        Assert.Equal(geometry.Tangent.X, (geometry.End.X - baseX) / 7, 9);
        Assert.Equal(geometry.Tangent.Y, (geometry.End.Y - baseY) / 7, 9);
        var tangent = new Vector(geometry.End.X - geometry.Control2.X, geometry.End.Y - geometry.Control2.Y);
        Assert.Equal(geometry.Tangent, tangent / tangent.Length);
        Assert.InRange(new Vector(geometry.End.X - target.X, geometry.End.Y - target.Y).Length,
            Math.Max(6, 33 * zoom) + 1.99, Math.Max(6, 33 * zoom) + 2.01);
    }

    private static NexusCanvas Canvas(Control graph) => Assert.Single(graph.GetVisualDescendants().OfType<NexusCanvas>());
    private static Button Button(Control graph, string label) { graph.UpdateLayout(); return graph.GetVisualDescendants().OfType<Button>().Single(b =>
        Avalonia.Automation.AutomationProperties.GetName(b) == label || b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == label)); }
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    private static RuntimeEvent Event(string id, RuntimeEventKind kind) => new() {
        Id = id, Kind = kind, Agent = "Engineer", RunId = "run", TaskId = "build", Title = id, Source = RuntimeEventSource.Provider };

    [AvaloniaFact]
    public void Pan_zoom_keyboard_click_and_updates_preserve_world_positions_and_viewport()
    {
        var session = NexusTests.Fixture(); var state = new CollaborationGraphState();
        var start = Event("start", RuntimeEventKind.AgentStarted);
        var graph = Assert.IsType<NexusGraphView>(RuntimeGraph.Build(session, [start], _ => { }, "", live: true, graphState: state));
        var host = new Window { Width = 1200, Height = 880, Content = graph }; host.Show(); host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        try
        {
            var canvas = Canvas(graph); var positions = canvas.Positions.ToDictionary();
            var point = canvas.TranslatePoint(new Point(80, 80), host)!.Value;
            var before = canvas.Pan;
            host.MouseDown(point, MouseButton.Middle); host.MouseMove(point + new Vector(70, 30)); host.MouseUp(point + new Vector(70, 30), MouseButton.Middle);
            Assert.Equal(before + new Vector(70, 30), canvas.Pan);
            canvas.Scale(1.2); var zoom = canvas.Zoom; var pan = canvas.Pan;
            RuntimeGraph.Update(graph, session, [start, Event("tool", RuntimeEventKind.ToolStarted) with { NativeId = "tool" }], _ => { }, "", live: true);
            Assert.Equal(zoom, canvas.Zoom); Assert.Equal(pan, canvas.Pan);
            foreach (var pair in positions) Assert.Equal(pair.Value, canvas.Positions[pair.Key]);
            canvas.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            Assert.NotNull(graph.SelectedEntity);
            Assert.Equal(zoom, canvas.Zoom); Assert.Equal(pan, canvas.Pan);
            foreach (var node in graph.Snapshot.Entities.Take(4))
            {
                Assert.True(graph.Select(node.Id));
                graph.FocusNeighborhood();
                graph.ShowAll();
                Assert.Equal(zoom, canvas.Zoom); Assert.Equal(pan, canvas.Pan);
            }
            var selected = graph.SelectedEntity!.Id;
            RuntimeGraph.Update(graph, session, [start], _ => { }, "tool", live: true);
            Assert.Equal(selected, graph.SelectedEntity?.Id);
            Assert.Equal(zoom, canvas.Zoom); Assert.Equal(pan, canvas.Pan);
            Assert.True(state.HasNexusViewport); Assert.Equal(canvas.Zoom, state.NexusZoom);
            var saved = System.Text.Json.JsonSerializer.Deserialize<CollaborationGraphState>(System.Text.Json.JsonSerializer.Serialize(state))!;
            var restored = new NexusGraphView(session, [start], _ => { }, "", true, saved);
            host.Content = restored; host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(saved.NexusZoom, Canvas(restored).Zoom); Assert.Equal(new Vector(saved.NexusPanX, saved.NexusPanY), Canvas(restored).Pan);
        }
        finally { graph.CloseWorkspace(); host.Close(); }
    }

    [AvaloniaFact]
    public void Search_focus_resource_action_and_expand_share_one_renderer()
    {
        var session = NexusTests.Fixture(); string? opened = null;
        var graph = new NexusGraphView(session, [], _ => { }, "", false, open: path => opened = path);
        var host = new Window { Width = 1200, Height = 880, Content = graph }; host.Show(); host.UpdateLayout();
        try
        {
            Assert.True(graph.Find("Design notes")); graph.FocusNeighborhood(); Assert.True(graph.IsNeighborhoodFocused);
            Click(Button(graph, "Open resource")); Assert.Equal(session.Artifacts[0].Path, opened);
            Click(Button(graph, "Close inspector")); Assert.Null(graph.SelectedEntity); Assert.False(graph.IsNeighborhoodFocused);
            Assert.False(graph.Find("no such entity"));
            Click(Button(graph, "Expand")); var expanded = Assert.Single(host.OwnedWindows); expanded.UpdateLayout();
            Assert.Equal("Nexus · " + Trex.Core.TrexInfo.DisplayName, expanded.Title); Assert.IsType<NexusGraphView>(expanded.Content);
            graph.CloseWorkspace(); Assert.Empty(host.OwnedWindows);
        }
        finally { graph.CloseWorkspace(); host.Close(); }
    }

    [AvaloniaFact]
    public void Grouped_runtime_selection_retains_raw_identity_and_completion_state()
    {
        var events = new[] { Event("start", RuntimeEventKind.AgentStarted), Event("read-1", RuntimeEventKind.FileRead),
            Event("read-2", RuntimeEventKind.FileRead), Event("usage", RuntimeEventKind.UsageUpdated) };
        var state = new CollaborationGraphState(); string? selected = null;
        var graph = new NexusGraphView(null, events, id => selected = id, "", true, state);
        Assert.True(graph.Select("read-1")); Assert.Equal("read-1", selected); Assert.Equal("read-1", state.Selected);
        Assert.True(graph.Select("usage")); Assert.Equal("usage", state.Selected);
        graph.Update(null, [.. events, Event("failed", RuntimeEventKind.Error) with { State = "Failed", ExitCode = 1 }], _ => { }, "start", true);
        var agent = Assert.Single(graph.Snapshot.Entities, n => n.Kind == NexusKind.Agent);
        Assert.Equal("Failed", agent.State); Assert.False(agent.Active); Assert.True(agent.Failed);
        Assert.Contains("read-1", agent.EvidenceIds!); Assert.False(graph.Select("missing"));
        graph.CloseWorkspace();
    }

    [Fact]
    public void Synthetic_completion_and_parallel_workers_do_not_finish_other_actors()
    {
        var graph = NexusAdapter.Build(null, [Event("root", RuntimeEventKind.AgentStarted),
            Event("demo-end", RuntimeEventKind.AgentCompleted) with { Source = RuntimeEventSource.Synthetic },
            Event("a", RuntimeEventKind.SubAgentStarted) with { NativeId = "a", ParentId = "run" },
            Event("b", RuntimeEventKind.SubAgentStarted) with { NativeId = "b", ParentId = "run" },
            Event("end-b", RuntimeEventKind.SubAgentCompleted) with { NativeId = "b", ParentId = "run" }], true, "");
        Assert.Equal("Working", graph.Entities.Single(n => n.Kind == NexusKind.Agent && n.EvidenceIds?.Contains("root") == true).State);
        Assert.Equal("Working", graph.Entities.Single(n => n.Kind == NexusKind.Agent && n.EvidenceIds?.Contains("a") == true).State);
        Assert.Equal("Finished", graph.Entities.Single(n => n.Kind == NexusKind.Agent && n.EvidenceIds?.Contains("b") == true).State);
    }

    [AvaloniaTheory]
    [InlineData(0, 420)]
    [InlineData(1000, 720)]
    [InlineData(1000, 1600)]
    public void Empty_and_dense_histories_render_and_append_without_viewport_drift(int count, int width)
    {
        var events = Enumerable.Range(0, count).Select(i => Event("tool-" + i, RuntimeEventKind.ToolCompleted) with { NativeId = "tool-" + i }).ToArray();
        var graph = new NexusGraphView(null, events, _ => { }, "", false);
        var host = new Window { Width = width, Height = 900, Content = graph }; host.Show(); host.UpdateLayout(); Dispatcher.UIThread.RunJobs(); graph.Fit();
        try
        {
            Assert.InRange(graph.Snapshot.Entities.Count, 0, 400); Assert.InRange(graph.Snapshot.Relationships.Count, 0, 1000);
            var canvas = Canvas(graph); var boxes = canvas.Positions.Values.ToArray();
            for (var a = 0; a < boxes.Length; a++) for (var b = a + 1; b < boxes.Length; b++) Assert.False(boxes[a].Intersects(boxes[b]));
            canvas.Scale(1.1); var zoom = canvas.Zoom; var pan = canvas.Pan;
            for (var i = 0; i < 25; i++) graph.Update(null, [.. events, Event("status", RuntimeEventKind.Status)], _ => { }, "", false);
            Assert.Equal(zoom, canvas.Zoom); Assert.Equal(pan, canvas.Pan);
            using var frame = host.CaptureRenderedFrame(); Assert.NotNull(frame);
        }
        finally { graph.CloseWorkspace(); host.Close(); }
    }

    [AvaloniaFact]
    public async Task Cancelled_context_cannot_reappear_after_permission_refresh()
    {
        var session = NexusTests.Fixture();
        var pending = new TaskCompletionSource<NexusContext>(); var calls = 0;
        var graph = new NexusGraphView(session, [], _ => { }, "", false, loadContext: _ => ++calls == 1 ? pending.Task :
            Task.FromResult(new NexusContext(session.Project, [], [], "Denied")));
        var host = new Window { Content = graph, Width = 900, Height = 700 }; host.Show(); host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        try
        {
            Assert.Equal(1, calls); graph.RefreshContext();
            pending.SetResult(new(session.Project, [new("private", NexusKind.Memory, "Old permission data", "Stored", "fixture")], [], ""));
            await Task.Yield(); Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(graph.Snapshot.Entities, n => n.Id == "private");
        }
        finally { graph.CloseWorkspace(); host.Close(); }
    }

    [AvaloniaFact]
    public void Live_work_uses_nexus_for_saved_tasks_without_runtime_events()
    {
        var root = Path.Combine(Path.GetTempPath(), "nexus-room-" + Guid.NewGuid().ToString("N"));
        var core = new Trex.Core.TrexCore(Trex.Core.Platform.PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core); var main = new MainWindow(workspace);
        try
        {
            workspace.ShowSession(NexusTests.Fixture()); main.Navigate("room"); main.Show();
            var page = main.Page<RoomPage>("room");
            Assert.Single(page.View.GetVisualDescendants().OfType<TabControl>()).SelectedIndex = 1; main.UpdateLayout();
            var graph = Assert.Single(page.View.GetVisualDescendants().OfType<NexusGraphView>());
            Assert.Equal(3, graph.Snapshot.Entities.Count(n => n.Kind == NexusKind.Task));
            Assert.Contains(graph.Snapshot.Relationships, e => e.Kind == NexusRelationKind.Dependency);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
