using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

// Synthetic operational fixtures; these tests do not invoke a provider.
public sealed class TrexAgentGraphTests
{
    [Fact]
    public void Projection_adds_tool_and_artifact_nodes_only_from_reported_evidence()
    {
        var session = new Session { Id = "fixture", Tasks = [new() { Id = "build", Title = "Build report", Agent = "Engineer" }],
            Artifacts = [new() { Name = "report.md", Path = "reports/report.md", TaskId = "build", MediaType = "text/markdown" }] };
        var events = new[] {
            new RuntimeEvent { Id = "start", SessionId = session.Id, Agent = "Engineer", RunId = "run", TaskId = "build", Kind = RuntimeEventKind.AgentStarted },
            new RuntimeEvent { Id = "tool", SessionId = session.Id, Agent = "Engineer", RunId = "run", NativeId = "call-1", TaskId = "build",
                Kind = RuntimeEventKind.ToolStarted, Title = "Read source", Source = RuntimeEventSource.Provider }
        };

        var graph = AgentGraphProjection.Build(events, session);

        var tool = Assert.Single(graph.Nodes, node => node.Kind == AgentGraphNodeKind.Tool);
        var artifact = Assert.Single(graph.Nodes, node => node.Kind == AgentGraphNodeKind.Artifact);
        Assert.Contains(graph.Edges, edge => edge.To == tool.Key && edge.Kind == "Executed");
        Assert.Contains(graph.Edges, edge => edge.From == graph.Nodes.Single(node => node.Kind == AgentGraphNodeKind.Task).Key
            && edge.To == tool.Key && edge.Kind == "Uses");
        Assert.Contains(graph.Edges, edge => edge.To == artifact.Key && edge.Kind == "Produced");
        Assert.Equal("reports/report.md", artifact.NavigationPath);
    }

    [Fact]
    public void Projection_does_not_invent_tools_or_artifacts_from_agent_roster_or_prose()
    {
        var session = new Session { Id = "fixture", Agents = ["Roster only"] };
        var events = new[] { new RuntimeEvent { Id = "note", SessionId = session.Id, Agent = "Writer", Title = "I may use a browser later",
            Kind = RuntimeEventKind.Status, Source = RuntimeEventSource.Provider } };

        var graph = AgentGraphProjection.Build(events, session);

        Assert.DoesNotContain(graph.Nodes, node => node.Kind is AgentGraphNodeKind.Tool or AgentGraphNodeKind.Artifact);
        Assert.DoesNotContain(graph.Nodes, node => node.Title == "Roster only");
    }

    [Fact]
    public void Git_recovery_reference_is_not_offered_as_a_file_preview()
    {
        var session = new Session { Artifacts = [new() { Kind = ArtifactKind.Snapshot, Name = "Recovery snapshot", Path = "git-reference" }] };
        var graph = AgentGraphProjection.Build([], session, live: false);
        Assert.Empty(Assert.Single(graph.Nodes, node => node.Kind == AgentGraphNodeKind.Artifact).NavigationPath);
    }

    [Fact]
    public void Repeated_output_records_update_one_endpoint_without_duplicate_keys()
    {
        var session = new Session { Artifacts = [new() { Name = "report.md", Path = "report.md", Detail = "Earlier" },
            new() { Name = "report.md", Path = "report.md", Detail = "Updated" }] };
        var graph = AgentGraphProjection.Build([], session, live: false);
        var output = Assert.Single(graph.Nodes, node => node.Kind == AgentGraphNodeKind.Artifact);
        Assert.Equal("Updated", output.Detail);
        Assert.Single(NexusAdapter.Build(session, [], false, "").Entities);
    }

    [Fact]
    public void Conversation_projection_appends_turns_without_collapsing_session_scoped_work()
    {
        static (Session Session, RuntimeEvent[] Events) Turn(string sessionId, string eventId, string runId) 
        {
            var session = new Session { Id = sessionId, Status = SessionStatus.Unverified,
                Tasks = [new() { Id = "task", Title = "Same visible task", Agent = "Engineer", State = TaskState.Done }],
                Runs = [new() { Agent = "Engineer", AgentId = "agent-engineer", Provider = "fixture-provider", RunId = runId, TaskId = "task", Outcome = "Ok" }],
                Artifacts = [new() { Name = "report.md", Path = "report.md", TaskId = "task", Detail = sessionId }] };
            var item = new RuntimeEvent { Id = eventId, SessionId = sessionId, RunId = runId, TaskId = "task", Agent = "Engineer",
                Kind = RuntimeEventKind.AgentStarted, Source = RuntimeEventSource.Provider, Title = "Observed turn" };
            var tool = new RuntimeEvent { Id = eventId + "-tool", SessionId = sessionId, RunId = runId, NativeId = "same-tool",
                TaskId = "task", Agent = "Engineer", Kind = RuntimeEventKind.ToolCompleted, Source = RuntimeEventSource.Provider, Title = "Read report" };
            return (session, [item, tool]);
        }
        var first = Turn("turn-one", "event-one", "run-one");
        var second = Turn("turn-two", "event-two", "run-two");

        var graph = AgentGraphProjection.BuildConversation([first, second], live: false);

        var actor = Assert.Single(graph.Nodes, node => node.Kind == AgentGraphNodeKind.Agent);
        Assert.Equal(4, actor.Evidence.Length);
        Assert.Equal(2, graph.Nodes.Count(node => node.Kind == AgentGraphNodeKind.Task));
        Assert.Equal(2, graph.Nodes.Where(node => node.Kind == AgentGraphNodeKind.Task).Select(node => node.Key).Distinct().Count());
        Assert.Equal(2, graph.Nodes.Count(node => node.Kind == AgentGraphNodeKind.Tool));
        Assert.Equal(2, graph.Nodes.Count(node => node.Kind == AgentGraphNodeKind.Artifact));
        Assert.All(graph.Edges.Where(edge => edge.Kind == "Assigned"), edge => Assert.Equal(actor.Key, edge.From));
    }

    [Fact]
    public void Conversation_projection_deduplicates_replayed_evidence_and_shows_one_circle_per_agent_across_turns()
    {
        var session = new Session { Id = "turn-one", Status = SessionStatus.Unverified };
        var start = new RuntimeEvent { Id = "event-one", SessionId = session.Id, RunId = "run-one", Agent = "Same label",
            Kind = RuntimeEventKind.AgentStarted, Source = RuntimeEventSource.Provider };
        var duplicate = AgentGraphProjection.BuildConversation([(session, new[] { start }), (session, new[] { start })], live: false);
        Assert.Single(Assert.Single(duplicate.Nodes, node => node.Kind == AgentGraphNodeKind.Agent).Evidence);

        var other = new Session { Id = "turn-two", Status = SessionStatus.Unverified };
        var secondStart = start with { Id = "event-two", SessionId = other.Id, RunId = "run-two" };
        var unproven = AgentGraphProjection.BuildConversation([(session, new[] { start }), (other, new[] { secondStart })], live: false);
        // The same agent answering again in the same chat is the same circle, not a new one per message.
        Assert.Single(unproven.Nodes, node => node.Kind == AgentGraphNodeKind.Agent);
        var differentAgent = AgentGraphProjection.BuildConversation([(session, new[] { start }), (other, new[] { secondStart with { Agent = "Another label" } })], live: false);
        Assert.Equal(2, differentAgent.Nodes.Count(node => node.Kind == AgentGraphNodeKind.Agent));
    }

}



