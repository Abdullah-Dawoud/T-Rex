using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;
using Path = System.IO.Path;

namespace Trex.Desktop.Tests;

public sealed class TrexWorkflowGraphTests
{
    [Fact]
    public void Repair_attempts_share_one_task_and_legacy_images_route_to_the_preview()
    {
        var project = Path.Combine(Path.GetTempPath(), "trex-graph-project");
        var image = Path.Combine(project, "render.png");
        var session = new Session { Id = "request", Project = project, Status = SessionStatus.OutputReadyReviewIncomplete,
            Tasks = [new() { Id = "first", Title = "Generate image", State = TaskState.Failed },
                new() { Id = "retry", Title = "Generate image again", State = TaskState.Done, RepairFor = ["first"] }],
            Artifacts = [new() { Path = image, Name = "render.png", Kind = ArtifactKind.File, TaskId = "retry" }],
            Runs = [new() { TaskId = "first", Outcome = "Failed", Reason = "Disconnected" }, new() { TaskId = "retry", Outcome = "Ok" }] };
        var events = new[] { Event("command-1", RuntimeEventKind.CommandStarted) with { TaskId = "first" },
            Event("command-2", RuntimeEventKind.CommandStarted) with { TaskId = "retry" },
            Event("result", RuntimeEventKind.TaskCompleted) };
        var graph = AgentGraphProjection.Build(events, session, live: false);
        var task = Assert.Single(graph.Nodes, node => node.Kind == AgentGraphNodeKind.Task);
        Assert.Equal("Recovered", task.State);
        Assert.Contains("Disconnected", task.AttemptDetails);
        var artifact = Assert.Single(graph.Nodes, node => node.Kind == AgentGraphNodeKind.Artifact);
        Assert.Equal(image, artifact.ThumbnailPath);
        Assert.Equal(image, artifact.NavigationPath);
        Assert.Contains(graph.Edges, edge => edge.From == task.Key && edge.To == artifact.Key);
        Assert.Single(graph.Nodes, node => node.Kind == AgentGraphNodeKind.Tool);
        // The graph renders the status text; it does not own the wording, so this reads the same source the screen does.
        Assert.Equal(SessionStatusText.Label(session.Status), Assert.Single(graph.Nodes, node => node.Kind == AgentGraphNodeKind.Result).State);
    }

    private static IEnumerable<Button> Nodes(Control graph) => graph.GetVisualDescendants().OfType<Button>().Where(button => button.Tag is string);
    private static RuntimeEvent Event(string id, RuntimeEventKind kind) => new()
    { Id = id, Kind = kind, Agent = "Codex · المهندس", RunId = "run-1", Title = id, Source = RuntimeEventSource.Synthetic };
}




