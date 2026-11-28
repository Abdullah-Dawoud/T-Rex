using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class NexusTests
{
    [AvaloniaFact]
    public async Task Project_context_loads_real_memory_and_graphify_without_cross_project_or_path_leaks()
    {
        var root = Path.Combine(Path.GetTempPath(), "nexus-context-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var core = new Trex.Core.TrexCore(Trex.Core.Platform.PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false; core.Settings.Permissions.ReadFiles = true;
        var workspace = new Workspace(core, project);
        try
        {
            workspace.Project!.MemoryEnabled = true; workspace.Project.GraphifyEnabled = true;
            var own = core.Memory.Project(project); var foreign = core.Memory.Project(Path.Combine(root, "foreign"));
            core.Memory.Record(Trex.Core.Memory.MemoryGrant.User(own.Id), new() { Content = "Nexus boundary decision", Source = new("user", "review", "Recorded decision") });
            core.Memory.Record(Trex.Core.Memory.MemoryGrant.User(foreign.Id), new() { Content = "Foreign private memory", Source = new("user", "foreign", "Foreign") });
            var graphFile = core.Graphify.GraphFile(project); Directory.CreateDirectory(Path.GetDirectoryName(graphFile)!);
            await File.WriteAllTextAsync(graphFile, """
                {"nodes":[{"id":"a","label":"ResourceRouter","source_file":"../private.txt"},{"id":"b","label":"PreviewLoader","source_file":"preview.cs"}],
                 "links":[{"source":"a","target":"b","relation":"calls","confidence":"INFERRED","source_file":"preview.cs","source_location":"L12"}]}
                """);
            var context = await workspace.LoadNexusContextAsync(project, default);
            Assert.Contains(context.Entities, n => n.Label == "Nexus boundary decision");
            Assert.DoesNotContain(context.Entities, n => n.Label == "Foreign private memory");
            Assert.Equal("", context.Entities.Single(n => n.Label == "ResourceRouter").Resource);
            Assert.Contains(context.Relationships, e => e.Confidence == "INFERRED" && e.Label == "calls");
            workspace.Settings.Permissions.ReadFiles = false;
            var denied = await workspace.LoadNexusContextAsync(project, default);
            Assert.Empty(denied.Entities);
        }
        finally { workspace.Shutdown(); }
    }

    internal static Session Fixture() => new() { Id = "nexus", Project = Path.GetFullPath("nexus-fixture"), Title = "Ship the workspace", Tasks = [
        new() { Id = "plan", Title = "Design resource contracts", Agent = "Architect", State = TaskState.Done },
        new() { Id = "build", Title = "Build preview engine", Agent = "Engineer", State = TaskState.Running, Dependencies = ["plan"] },
        new() { Id = "verify", Title = "Verify project boundaries", Agent = "Reviewer", State = TaskState.Queued, Dependencies = ["build"] }],
        Artifacts = [new() { Name = "Design notes", Path = Path.GetFullPath("nexus-fixture/design.md"), TaskId = "plan" }] };

    [Fact]
    public void Atlas_is_stable_separated_and_handles_hundreds_of_entities()
    {
        var layout = new NexusLayout();
        var nodes = Enumerable.Range(0, 260).Select(i => new NexusEntity("n" + i, (NexusKind)(1 + i % 7), "Entity " + i, "Recorded", "fixture")).ToArray();
        var first = layout.Arrange(nodes.Take(180).ToArray()).ToDictionary();
        var next = layout.Arrange(nodes);
        foreach (var pair in first) Assert.Equal(pair.Value, next[pair.Key]);
        var boxes = next.Values.ToArray();
        for (var i = 0; i < boxes.Length; i++) for (var j = i + 1; j < boxes.Length; j++)
            Assert.False(boxes[i].Intersects(boxes[j]));
    }

    [Fact]
    public void Context_from_another_project_is_not_merged()
    {
        var session = Fixture();
        var context = new NexusContext(Path.GetFullPath("other-project"), [new("private", NexusKind.Memory, "Foreign memory", "Current", "other")], [], "");
        var graph = NexusAdapter.Build(session, [], false, "", null, context);
        Assert.DoesNotContain(graph.Entities, n => n.Id == "private");
        Assert.Contains(graph.Entities, n => n.Kind == NexusKind.Project);
        Assert.All(graph.Relationships, edge => { Assert.Contains(graph.Entities, n => n.Id == edge.From); Assert.Contains(graph.Entities, n => n.Id == edge.To); });
    }

    [Fact]
    public void Unassigned_activity_and_request_milestones_do_not_invent_planned_tasks()
    {
        var graph = NexusAdapter.Build(null, [new() { Id = "request", Kind = RuntimeEventKind.RequestStarted, Title = "Goal" },
            new() { Id = "status", Kind = RuntimeEventKind.Status, Title = "Recorded status" }], false, "");
        Assert.DoesNotContain(graph.Entities, n => n.Kind == NexusKind.Task);
        Assert.All(graph.Entities, n => Assert.Equal(NexusKind.Activity, n.Kind));
    }

    [AvaloniaFact]
    public void New_default_renderer_searches_inspects_and_captures_both_themes()
    {
        var session = Fixture();
        foreach (var task in session.Tasks)
        {
            RuntimeEvents.Append(session, new() { Agent = task.Agent, TaskId = task.Id, RunId = task.Id, Kind = RuntimeEventKind.AgentStarted, Source = RuntimeEventSource.Synthetic, Title = task.Title });
            RuntimeEvents.Append(session, new() { Agent = task.Agent, TaskId = task.Id, RunId = task.Id, NativeId = "tool-" + task.Id, Kind = RuntimeEventKind.ToolStarted, Source = RuntimeEventSource.Synthetic, Title = "Inspect " + task.Id });
        }
        RuntimeEvents.Append(session, new() { Agent = "Architect", TaskId = "plan", Kind = RuntimeEventKind.MemoryRead, Source = RuntimeEventSource.Synthetic, Title = "Project architecture decisions", Detail = "Recorded project memory retrieval. Synthetic fixture." });
        RuntimeEvents.Append(session, new() { Agent = "Engineer", TaskId = "build", Kind = RuntimeEventKind.SkillUsed, Source = RuntimeEventSource.Synthetic, Title = "Verify resource boundaries" });
        var graph = Assert.IsType<NexusGraphView>(RuntimeGraph.Build(session, RuntimeEvents.Snapshot(session), _ => { }, "", live: true));
        var window = new Window { Width = 1280, Height = 880, Content = graph };
        var prior = Application.Current!.RequestedThemeVariant;
        window.Show(); window.UpdateLayout();
        try
        {
            Assert.True(graph.Find("preview"));
            Assert.Equal("Build preview engine", graph.SelectedEntity?.Label);
            graph.FocusNeighborhood();
            Assert.True(graph.IsNeighborhoodFocused);
            graph.ShowAll(); Assert.False(graph.IsNeighborhoodFocused);
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
            var output = Path.Combine(root!.FullName, ".tmp", "nexus-visuals"); Directory.CreateDirectory(output);
            foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            {
                Application.Current.RequestedThemeVariant = theme; window.RequestedThemeVariant = theme;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); graph.Fit();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame(); Assert.NotNull(frame);
                frame.Save(Path.Combine(output, "nexus-" + theme + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            window.Width = 420; Avalonia.Threading.Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); graph.Fit();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            using var narrow = window.CaptureRenderedFrame(); narrow!.Save(Path.Combine(output, "nexus-narrow.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            Application.Current.RequestedThemeVariant = prior;
        }
        finally { Application.Current!.RequestedThemeVariant = prior; graph.CloseWorkspace(); window.Close(); }
    }
}
